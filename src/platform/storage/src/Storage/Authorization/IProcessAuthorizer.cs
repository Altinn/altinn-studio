using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;
using Microsoft.AspNetCore.Mvc;

namespace Altinn.Platform.Storage.Authorization;

/// <summary>
/// Authorizer for process operations. To keep app policies simple, the app that owns the instance skips
/// policy evaluation: its workflow engine commits the app's process transitions. Storage cannot yet tell
/// an app token from other service owner tokens, so any token for the org that owns the app qualifies.
/// Every other caller is checked as each method describes. Each method returns null when the caller is
/// authorized, a 503 problem when Altinn Authorization gave no decision on any of the actions, and a 403
/// problem otherwise.
/// </summary>
public interface IProcessAuthorizer
{
    /// <summary>
    /// Determines if the user is authorized to perform process next for the current task.
    /// Checks authorization against the set of actions that allow process next for the current task type.
    /// An instance without a current task (an ended or not-started process) admits only the app.
    /// </summary>
    /// <param name="instance">The instance to authorize against.</param>
    /// <param name="nextProcessState">The incoming process state, used to handle flow type overrides (e.g. AbandonCurrentMoveToNext).</param>
    Task<ProblemDetails?> AuthorizeProcessNext(
        InstanceInternal instance,
        ProcessState nextProcessState
    );

    /// <summary>
    /// Determines if the user is authorized to lock an instance.
    /// Checks the task-type actions plus "reject", since the flow type is not known at lock time.
    /// </summary>
    Task<ProblemDetails?> AuthorizeInstanceLock(InstanceInternal instance);

    /// <summary>
    /// Determines if the user is authorized to lock a data element.
    /// Checks the task-type actions plus "reject", since the flow type is not known at lock time.
    /// </summary>
    Task<ProblemDetails?> AuthorizeDataElementLock(InstanceInternal instance);

    /// <summary>
    /// Determines if the user is authorized to update presentation texts.
    /// Checks the task-type actions plus "reject", since the flow type is not known at update time.
    /// </summary>
    Task<ProblemDetails?> AuthorizePresentationTextsUpdate(InstanceInternal instance);

    /// <summary>
    /// Determines if the user is authorized to update data values.
    /// Checks the task-type actions plus "reject", since the flow type is not known at update time.
    /// </summary>
    /// <param name="instance">The instance whose data values are updated.</param>
    /// <param name="syncAdapterBypass">
    /// Whether a caller with the sync adapter scope is authorized without asking the PDP. By default the PDP
    /// decides for the sync adapter as for any other caller.
    /// </param>
    Task<ProblemDetails?> AuthorizeDataValuesUpdate(
        InstanceInternal instance,
        bool syncAdapterBypass = false
    );
}
