using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Events;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands.AltinnEvents;

internal sealed class MovedToAltinnEvent : ISnapshotCommand
{
    public static string Key => "MovedToAltinnEvent";

    public string GetKey() => Key;

    private readonly IEventsClient _eventsClient;
    private readonly Telemetry? _telemetry;

    public MovedToAltinnEvent(IEventsClient eventsClient, Telemetry? telemetry = null)
    {
        _eventsClient = eventsClient;
        _telemetry = telemetry;
    }

    public async Task<WorkflowEngineCommandResult> Execute(SnapshotCommandContext context)
    {
        Instance instance = context.Instance;

        try
        {
            if (string.IsNullOrWhiteSpace(instance.Process?.CurrentTask?.ElementId))
                throw new InvalidOperationException(
                    "Current task is not set on instance process. Cannot raise movedTo event."
                );

            using (_telemetry?.StartProcessRegisterEventActivity(instance))
            {
                // The engine's step id is stable across every attempt of this step, so a retried
                // registration presents Events the same key and cannot raise the event twice.
                await _eventsClient.AddEvent(
                    $"app.instance.process.movedTo.{instance.Process.CurrentTask.ElementId}",
                    instance,
                    StorageAuthenticationMethod.ServiceOwner(),
                    context.Payload.StepId,
                    context.CancellationToken
                );
            }

            return new SuccessfulWorkflowEngineCommandResult();
        }
        catch (Exception ex)
        {
            return FailedWorkflowEngineCommandResult.Retryable(ex);
        }
    }
}
