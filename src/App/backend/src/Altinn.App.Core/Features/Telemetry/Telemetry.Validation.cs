using System.Diagnostics;
using Altinn.App.Core.Models;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    private static void InitValidation(InitContext context)
    {
        // Currently no initialization is needed
    }

    internal Activity? StartValidateInstanceAtTaskActivity(string taskId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);

        var activity = LibraryActivitySource.StartActivity("validation.validate_instance_at_task");
        activity?.SetTaskId(taskId);
        return activity;
    }

    internal Activity? StartValidateIncrementalActivity(string taskId, DataElementChanges changes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        ArgumentNullException.ThrowIfNull(changes);

        var activity = LibraryActivitySource.StartActivity("validation.validate_incremental");
        activity?.SetTaskId(taskId);
        var changesToValidate = changes.AllChanges;
        activity?.SetTag(InternalLabels.ChangedDataElementsCount, changesToValidate.Count);
        if (_validationEvents.IsEnabled(LogLevel.Information))
            LogEvent(
                _validationEvents,
                5,
                "altinn.validation.changed_data_elements",
                "Validating changed data elements",
                [
                    new(Labels.TaskId, taskId),
                    new(InternalLabels.ChangedDataElementsCount, changesToValidate.Count),
                    new(
                        "altinn.instance.changed_data_elements.ids",
                        changesToValidate.Select(c => c.DataElementIdentifier.Id).ToArray()
                    ),
                ]
            );
        return activity;
    }

    internal Activity? StartRunValidatorActivity(IValidator validator) =>
        ActivitySource
            .StartActivity("validation.run_validator")
            ?.SetTag(InternalLabels.ValidatorType, validator.GetType().Name)
            .SetTag(InternalLabels.ValidatorSource, validator.ValidationSource)
            .SetTag(InternalLabels.ValidatorRemoveHiddenData, validator.ShouldRunAfterRemovingHiddenData);
}
