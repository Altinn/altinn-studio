using System.Diagnostics;
using Altinn.App.Core.Models;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartVerifyDataElementsUnchangedSincePreviousChanges()
    {
        var activity = LibraryActivitySource.StartActivity("data.verify_elements_unchanged");
        return activity;
    }

    internal Activity? StartRemoveHiddenDataForValidation()
    {
        return LibraryActivitySource.StartActivity("data.remove_hidden_for_validation");
    }

    internal Activity? StartSaveChanges(DataElementChanges instance)
    {
        var activity = LibraryActivitySource.StartActivity("data.save_changes");
        activity?.AddTag("altinn.instance.changed_data_elements.count", instance.AllChanges.Count);
        return activity;
    }
}
