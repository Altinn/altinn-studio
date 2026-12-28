using System.Diagnostics;
using Labels = Altinn.App.Core.Features.Telemetry.InternalLabels;

namespace Altinn.App.Core.Features;

/// <summary>
/// Child operations can run in parallel. Collect their results on the request's server activity and write
/// its attributes once, when the request outcome is known. A handled child error need not fail the request.
/// </summary>
internal sealed class RequestSpanSummary
{
    private const string Key = "Altinn.App.RequestSpanSummary";
    private readonly Lock _gate = new();
    private int? _validationIssues;
    private int? _changedElements;
    private double? _validationSeconds;
    private double? _saveSeconds;
    private int _httpRequests;
    private string? _processOutcome;
    private string? _fromTaskId;
    private string? _toTaskId;
    private string? _fromTaskType;
    private string? _toTaskType;
    private Activity? _failedActivity;

    internal static RequestSpanSummary? Current
    {
        get
        {
            for (var activity = Activity.Current; activity is not null; activity = activity.Parent)
            {
                if (activity.Kind is ActivityKind.Server or ActivityKind.Consumer)
                {
                    return activity.GetCustomProperty(Key) as RequestSpanSummary;
                }
            }

            return null;
        }
    }

    internal static RequestSpanSummary Start(Activity entry)
    {
        var summary = new RequestSpanSummary();
        entry.SetCustomProperty(Key, summary);
        return summary;
    }

    internal void RecordValidation(int count)
    {
        lock (_gate)
            _validationIssues = (_validationIssues ?? 0) + count;
    }

    internal void RecordChanges(int count)
    {
        lock (_gate)
            _changedElements = (_changedElements ?? 0) + count;
    }

    internal void RecordHttpRequest() => Interlocked.Increment(ref _httpRequests);

    internal PhaseTimer TimeValidation() => new(this, validation: true);

    internal PhaseTimer TimeSave() => new(this, validation: false);

    // Measure the batch, not the individual validators that can run in parallel. Include failed attempts.
    internal readonly struct PhaseTimer(RequestSpanSummary summary, bool validation) : IDisposable
    {
        private readonly long _start = Stopwatch.GetTimestamp();

        public void Dispose()
        {
            var elapsed = Stopwatch.GetElapsedTime(_start).TotalSeconds;
            lock (summary._gate)
            {
                if (validation)
                    summary._validationSeconds = (summary._validationSeconds ?? 0) + elapsed;
                else
                    summary._saveSeconds = (summary._saveSeconds ?? 0) + elapsed;
            }
        }
    }

    internal void RecordProcessChange(
        string outcome,
        string? fromTaskId = null,
        string? toTaskId = null,
        string? fromTaskType = null,
        string? toTaskType = null
    )
    {
        lock (_gate)
        {
            _processOutcome = outcome;
            _fromTaskId = fromTaskId;
            _toTaskId = toTaskId;
            _fromTaskType = fromTaskType;
            _toTaskType = toTaskType;
        }
    }

    // A failure marks each span it passes through on its way out, innermost first, and the innermost one
    // is the phase that failed. A span that is not an ancestor of the recorded one failed on its own, after a
    // failure that was handled, so it takes the recorded one's place.
    internal void RecordFailure(Activity activity)
    {
        lock (_gate)
        {
            if (_failedActivity is null || !IsAncestor(activity, _failedActivity))
                _failedActivity = activity;
        }
    }

    private static bool IsAncestor(Activity candidate, Activity activity)
    {
        for (var parent = activity.Parent; parent is not null; parent = parent.Parent)
        {
            if (ReferenceEquals(parent, candidate))
                return true;
        }

        return false;
    }

    internal void Complete(Activity entry, int statusCode, Exception? exception)
    {
        entry.SetCustomProperty(Key, null);
        lock (_gate)
        {
            if (_validationIssues is { } issues)
                entry.SetTag(Labels.ValidationTotalIssueCount, issues);
            if (_changedElements is { } changes)
                entry.SetTag(Labels.ChangedDataElementsCount, changes);
            if (_validationSeconds is { } validationSeconds)
                entry.SetTag(Labels.ValidationDuration, validationSeconds);
            if (_saveSeconds is { } saveSeconds)
                entry.SetTag(Labels.SaveDuration, saveSeconds);
            if (_httpRequests > 0)
                entry.SetTag(Labels.HttpClientRequestCount, _httpRequests);
            if (_processOutcome is not null)
            {
                entry.SetTag(Labels.ProcessOutcome, _processOutcome);
                entry.SetTag(Labels.ProcessFromTaskId, _fromTaskId);
                entry.SetTag(Labels.ProcessToTaskId, _toTaskId);
                entry.SetTag(Labels.ProcessFromTaskType, _fromTaskType);
                entry.SetTag(Labels.ProcessToTaskType, _toTaskType);
            }

            // ASP.NET Core sets the status and error.type of a failed request's span when the request ends.
            if ((statusCode >= 500 || exception is not null) && _failedActivity is not null)
                entry.SetTag(Labels.FailedPhase, _failedActivity.OperationName);
            _failedActivity = null;
        }
    }
}
