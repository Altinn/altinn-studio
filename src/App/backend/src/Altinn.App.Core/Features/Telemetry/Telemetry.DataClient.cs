using System.Diagnostics;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartInsertFormDataActivity(Instance? instance)
    {
        var activity = LibraryActivitySource.StartActivity("data.insert_form");
        activity?.SetInstanceId(instance);
        return activity;
    }

    internal Activity? StartUpdateDataActivity(Guid instanceId, Guid dataElementId)
    {
        var activity = LibraryActivitySource.StartActivity("data.update");
        activity?.SetInstanceId(instanceId);
        activity?.SetDataElementId(dataElementId);
        return activity;
    }

    internal Activity? StartUpdateDataActivity(Instance instance, DataElement dataElement)
    {
        var activity = LibraryActivitySource.StartActivity("data.update");
        activity?.SetInstanceId(instance);
        activity?.SetDataElementId(dataElement);
        return activity;
    }

    internal Activity? StartGetBinaryDataActivity(Guid instanceId, Guid dataElementId)
    {
        var activity = LibraryActivitySource.StartActivity("data.get_binary");
        activity?.SetInstanceId(instanceId);
        activity?.SetDataElementId(dataElementId);
        return activity;
    }

    internal Activity? StartGetBinaryDataListActivity(Guid? instanceId, int? partyId)
    {
        var activity = LibraryActivitySource.StartActivity("data.list_binary");
        activity?.SetInstanceId(instanceId);
        activity?.SetInstanceOwnerPartyId(partyId);
        return activity;
    }

    internal Activity? StartInsertBinaryDataActivity(Guid? instanceId, int? partyId)
    {
        var activity = LibraryActivitySource.StartActivity("data.insert_binary");
        activity?.SetInstanceId(instanceId);
        activity?.SetInstanceOwnerPartyId(partyId);
        return activity;
    }

    internal Activity? StartInsertBinaryDataActivity(string? instanceId)
    {
        var activity = LibraryActivitySource.StartActivity("data.insert_binary");
        activity?.SetInstanceId(instanceId);
        return activity;
    }

    internal Activity? StartUpdateBinaryDataActivity(Guid? instanceId, int? partyId)
    {
        var activity = LibraryActivitySource.StartActivity("data.update_binary");
        activity?.SetInstanceId(instanceId);
        activity?.SetInstanceOwnerPartyId(partyId);
        return activity;
    }

    internal Activity? StartUpdateBinaryDataActivity(string? instanceId)
    {
        var activity = LibraryActivitySource.StartActivity("data.update_binary");
        activity?.SetInstanceId(instanceId);
        return activity;
    }

    internal Activity? StartUpdateDataActivity(Instance? instance)
    {
        var activity = LibraryActivitySource.StartActivity("data.update");
        activity?.SetInstanceId(instance);
        return activity;
    }

    internal Activity? StartDeleteDataActivity(Guid? instanceId, int? partyId)
    {
        var activity = LibraryActivitySource.StartActivity("data.delete");
        activity?.SetInstanceId(instanceId);
        activity?.SetInstanceOwnerPartyId(partyId);
        return activity;
    }

    internal Activity? StartGetFormDataActivity(Guid? instanceId, int? partyId)
    {
        var activity = LibraryActivitySource.StartActivity("data.get_form");
        activity?.SetInstanceId(instanceId);
        activity?.SetInstanceOwnerPartyId(partyId);
        return activity;
    }

    internal Activity? StartGetFormDataActivity(Instance? instance)
    {
        var activity = LibraryActivitySource.StartActivity("data.get_form");
        activity?.SetInstanceId(instance);
        return activity;
    }

    internal Activity? StartLockDataElementActivity(string? instanceId, Guid? dataGuid)
    {
        var activity = LibraryActivitySource.StartActivity("data.lock_element");
        activity?.SetInstanceId(instanceId);
        activity?.SetDataElementId(dataGuid);
        return activity;
    }

    internal Activity? StartUnlockDataElementActivity(string? instanceId, Guid? dataGuid)
    {
        var activity = LibraryActivitySource.StartActivity("data.unlock_element");
        activity?.SetInstanceId(instanceId);
        activity?.SetDataElementId(dataGuid);
        return activity;
    }
}
