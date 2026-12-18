using System.Diagnostics;
using Altinn.App.Core.Internal.Process.Authorization;
using Altinn.App.Core.Models;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartClientGetPartyListActivity() =>
        LibraryActivitySource.StartActivity("authorization.fetch_party_list");

    internal Activity? StartClientValidateSelectedPartyActivity(int partyId)
    {
        var activity = LibraryActivitySource.StartActivity("authorization.check_party_access");
        activity?.SetInstanceOwnerPartyId(partyId);
        return activity;
    }

    internal Activity? StartClientAuthorizeActionActivity(
        InstanceIdentifier instanceIdentifier,
        string action,
        string? taskId = null
    )
    {
        var activity = LibraryActivitySource.StartActivity("authorization.request_action_decision");

        activity?.SetInstanceId(instanceIdentifier.InstanceGuid);
        activity?.SetInstanceOwnerPartyId(instanceIdentifier.InstanceOwnerPartyId);
        activity?.SetTag(InternalLabels.AuthorizationAction, action);
        activity?.SetTaskId(taskId);

        return activity;
    }

    internal Activity? StartClientAuthorizeActionsActivity(Platform.Storage.Interface.Models.Instance instance)
    {
        var activity = LibraryActivitySource.StartActivity("authorization.request_action_decisions");

        activity?.SetInstanceId(instance);

        return activity;
    }

    internal Activity? StartClientGetRolesActivity(int userId)
    {
        var activity = LibraryActivitySource.StartActivity("authorization.get_roles");

        activity?.SetUserId(userId);

        return activity;
    }

    internal Activity? StartClientIsAuthorizerActivity(
        IUserActionAuthorizerProvider authorizer,
        string? taskId,
        string action
    )
    {
        var activity = LibraryActivitySource.StartActivity("authorization.match_authorizer_for_request");
        if (activity is not null)
        {
            activity.SetTaskId(taskId);
            if (authorizer.TaskId is not null)
                activity.SetTag(InternalLabels.AuthorizerTaskId, authorizer.TaskId);
            if (authorizer.Action is not null)
                activity.SetTag(InternalLabels.AuthorizerAction, authorizer.Action);
            activity.SetTag(InternalLabels.AuthorizationAction, action);
        }
        return activity;
    }
}
