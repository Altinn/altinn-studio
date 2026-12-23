using System.Diagnostics;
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
}
