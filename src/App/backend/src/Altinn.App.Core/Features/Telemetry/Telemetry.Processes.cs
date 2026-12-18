using System.Diagnostics;
using System.Net;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Models.Process;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Logging;
using static Altinn.App.Core.Features.Telemetry.Processes;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    private void InitProcesses(InitContext context)
    {
        InitMetricCounter(context, MetricNameProcessesStarted, "{process}", "Processes the app started.");
        InitMetricCounter(context, MetricNameProcessesEnded, "{process}", "Processes that ended.");
        InitMetricHistogram(
            context,
            MetricNameProcessesDuration,
            "Time from a process's start until it ended.",
            InstanceLifetimeBuckets
        );
    }

    internal void ProcessStarted()
    {
        _counters[MetricNameProcessesStarted].Add(1);
    }

    internal void ProcessEnded(ProcessStateChange processChange)
    {
        if (processChange?.NewProcessState is not { Ended: { } ended } state)
        {
            return;
        }

        _counters[MetricNameProcessesEnded].Add(1);
        if (state.Started is { } started)
        {
            _histograms[MetricNameProcessesDuration].Record((ended - started).TotalSeconds);
        }
    }

    internal static void SetProcessException(Activity? activity, Exception exception)
    {
        // ProcessController treats a competing submission as a conflict. Other workflow submission errors
        // fail the request even when the engine returned a 4xx.
        var status = exception switch
        {
            InstanceStateConflictException
            or WorkflowSubmissionFailedException { StatusCode: HttpStatusCode.Conflict } => HttpStatusCode.Conflict,
            PlatformHttpException platform => platform.StatusCode,
            ServiceException service => service.StatusCode,
            _ => HttpStatusCode.InternalServerError,
        };
        var error = status switch
        {
            HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed => ProcessErrorType.Conflict,
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => ProcessErrorType.Unauthorized,
            >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError => ProcessErrorType.BadRequest,
            _ => ProcessErrorType.Internal,
        };
        activity?.SetTag(InternalLabels.ProcessErrorType, error.ToString());
        if (error == ProcessErrorType.Internal)
            activity?.Errored(exception);
    }

    internal void SetProcessChangeResult(Activity? activity, ProcessChangeResult result)
    {
        if (!result.Success)
        {
            activity?.SetTag(InternalLabels.ProcessErrorType, result.ErrorType.ToString());
            // Expected refusals such as validation failures should not force the gateway to keep the trace.
            if (result.IsServerError)
            {
                var errorType = result.WorkflowFailure?.Kind switch
                {
                    WorkflowFailureKind.StepFailed => "workflow_step_failed",
                    WorkflowFailureKind.DependencyFailed => "workflow_dependency_failed",
                    WorkflowFailureKind.EngineFault => "workflow_engine_fault",
                    WorkflowFailureKind.Timeout => "workflow_timeout",
                    _ => "process_change_failed",
                };
                activity?.Errored(errorType, "Process change failed");
            }
        }

        if (result.ProcessStateChange is not { } change)
            return;

        var from = change.OldProcessState?.CurrentTask?.ElementId;
        var to = change.NewProcessState?.CurrentTask?.ElementId;
        activity?.SetTag(InternalLabels.ProcessFromTaskId, from);
        activity?.SetTag(InternalLabels.ProcessToTaskId, to);

        if (_processEvents.IsEnabled(LogLevel.Information))
        {
            List<KeyValuePair<string, object?>> fields =
            [
                new(InternalLabels.ProcessFromTaskId, from),
                new(InternalLabels.ProcessToTaskId, to),
                new("altinn.process.from.started", change.OldProcessState?.Started),
                new("altinn.process.from.ended", change.OldProcessState?.Ended),
                new("altinn.process.to.started", change.NewProcessState?.Started),
            ];
            if (change.Events is { } events)
            {
                fields.Add(new(Labels.InstanceEventsCount, events.Count));
                fields.Add(new("altinn.process.event.types", events.Select(e => e.EventType).ToArray()));
                fields.Add(
                    new("altinn.process.event.data_ids", events.Select(e => e.DataId ?? string.Empty).ToArray())
                );
            }
            LogEvent(_processEvents, 1, "altinn.process.change", "Process state changed", fields);
        }
    }

    internal Activity? StartProcessStartActivity(Instance instance)
    {
        var activity = LibraryActivitySource.StartActivity("process.start");
        activity?.SetInstanceId(instance);
        return activity;
    }

    internal Activity? StartProcessNextActivity(Instance instance, string? action)
    {
        var activity = LibraryActivitySource.StartActivity("process.next");
        activity?.SetInstanceId(instance);
        activity?.SetTag(InternalLabels.ProcessAction, action);
        return activity;
    }

    internal Activity? StartProcessExecuteServiceTaskActivity(Instance instance, string serviceTaskType)
    {
        var activity = LibraryActivitySource.StartActivity("process.execute_service_task");
        activity?.SetInstanceId(instance);
        activity?.SetTag(InternalLabels.ProcessServiceTaskType, serviceTaskType);
        return activity;
    }

    internal Activity? StartProcessEndActivity(Instance instance)
    {
        var activity = LibraryActivitySource.StartActivity("process.end");
        activity?.SetInstanceId(instance);
        return activity;
    }

    internal Activity? StartProcessCallbackActivity(Guid instanceGuid, string commandKey)
    {
        var activity = LibraryActivitySource.StartActivity("process.callback");
        activity?.SetInstanceId(instanceGuid);
        activity?.SetTag(InternalLabels.ProcessCallbackCommand, commandKey);
        return activity;
    }

    internal Activity? StartProcessHandleUserActionActivity(Instance instance, string? action)
    {
        var activity = LibraryActivitySource.StartActivity("process.handle_user_action");
        activity?.SetInstanceId(instance);
        activity?.SetTag(InternalLabels.ProcessAction, action);
        return activity;
    }

    internal Activity? StartProcessMoveToNextActivity(Instance instance, string? action)
    {
        var activity = LibraryActivitySource.StartActivity("process.move_to_next");
        activity?.SetInstanceId(instance);
        activity?.SetTag(InternalLabels.ProcessAction, action);
        return activity;
    }

    internal Activity? StartProcessGenerateChangeEventActivity(Instance instance, string eventType)
    {
        var activity = LibraryActivitySource.StartActivity("process.generate_change_event");
        activity?.SetInstanceId(instance);
        activity?.SetTag(InternalLabels.ProcessEventType, eventType);
        return activity;
    }

    internal Activity? StartProcessLoadAuthDetailsActivity(string authType)
    {
        var activity = LibraryActivitySource.StartActivity("process.load_auth_details");
        activity?.SetTag(Labels.UserAuthenticationType, authType);
        return activity;
    }

    internal Activity? StartProcessRegisterEventActivity(Instance instance)
    {
        var activity = LibraryActivitySource.StartActivity("process.register_event");
        activity?.SetInstanceId(instance);
        return activity;
    }

    internal Activity? StartProcessNavigatorGetNextTaskActivity(
        Instance instance,
        string currentElement,
        string? action
    )
    {
        var activity = LibraryActivitySource.StartActivity("process.get_next_task");
        activity?.SetInstanceId(instance);
        activity?.SetTag(InternalLabels.ProcessCurrentElement, currentElement);
        activity?.SetTag(InternalLabels.ProcessAction, action);
        return activity;
    }

    internal static class Processes
    {
        internal static readonly string MetricNameProcessesStarted = Metrics.CreateLibName("processes.started");
        internal static readonly string MetricNameProcessesEnded = Metrics.CreateLibName("processes.ended");
        internal static readonly string MetricNameProcessesDuration = Metrics.CreateLibName("processes.duration");
    }
}
