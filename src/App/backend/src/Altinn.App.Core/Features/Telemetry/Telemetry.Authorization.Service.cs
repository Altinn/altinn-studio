using System.Diagnostics;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Models;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartGetPartyListActivity() =>
        LibraryActivitySource.StartActivity("authorization.get_party_list");

    internal Activity? StartValidateSelectedPartyActivity(int partyId)
    {
        var activity = LibraryActivitySource.StartActivity("authorization.validate_selected_party");
        activity?.SetInstanceOwnerPartyId(partyId);
        return activity;
    }

    internal Activity? StartAuthorizeActionActivity(
        InstanceIdentifier instanceIdentifier,
        string action,
        string? taskId = null
    )
    {
        var activity = LibraryActivitySource.StartActivity("authorization.authorize_action");

        activity?.SetInstanceId(instanceIdentifier.InstanceGuid);
        activity?.SetInstanceOwnerPartyId(instanceIdentifier.InstanceOwnerPartyId);
        activity?.SetTag(InternalLabels.AuthorizationAction, action);
        activity?.SetTaskId(taskId);
        return activity;
    }

    internal Activity? StartAuthorizeActionsActivity(
        Platform.Storage.Interface.Models.Instance instance,
        List<AltinnAction> actions
    )
    {
        var activity = LibraryActivitySource.StartActivity("authorization.authorize_actions");
        activity?.SetInstanceId(instance);
        activity?.SetTag(InternalLabels.ActionCount, actions.Count);
        if (_authorizationEvents.IsEnabled(LogLevel.Information))
            LogEvent(
                _authorizationEvents,
                3,
                "altinn.authorization.actions",
                "Checking permissions for actions",
                [
                    new(InternalLabels.ActionCount, actions.Count),
                    new("altinn.authorization.actions.values", actions.Select(a => a.Value).ToArray()),
                    new("altinn.authorization.actions.types", actions.Select(a => a.ActionType.ToString()).ToArray()),
                ]
            );
        return activity;
    }
}
