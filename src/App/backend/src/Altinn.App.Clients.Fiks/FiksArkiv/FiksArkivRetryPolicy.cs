using Altinn.App.Core.Features.Process;

namespace Altinn.App.Clients.Fiks.FiksArkiv;

internal sealed class FiksArkivRetryPolicy(TimeProvider timeProvider)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, long> _firstOutageFailures = [];

    private static readonly TimeSpan _outageHoldLimit = TimeSpan.FromHours(8);
    private static readonly TimeSpan _messageFailureHoldLimit = TimeSpan.FromMinutes(2);

    public readonly record struct RetryWindow(long Start, TimeSpan HeldFor, TimeSpan Limit, TimeSpan Delay)
    {
        public bool LastWait => HeldFor + Delay >= Limit;
    }

    // A timer can run late, or wake slightly early when the last delay is rounded to milliseconds.
    public bool ExpiredAfterWait(RetryWindow retry) =>
        retry.LastWait || timeProvider.GetElapsedTime(retry.Start) >= retry.Limit;

    // One broken reply should yield the queue sooner than an outage affecting every reply.
    public RetryWindow NextRetry(Guid messageId, ServiceTaskReplyForwardOutcome? outcome, long started, int attempt)
    {
        bool outage =
            outcome
            is ServiceTaskReplyForwardOutcome.EngineUnavailable
                or ServiceTaskReplyForwardOutcome.SigningUnavailable;
        long since = outage ? GetOrRecordFirstOutageFailure(messageId) : started;
        TimeSpan limit = outage ? _outageHoldLimit : _messageFailureHoldLimit;
        TimeSpan heldFor = timeProvider.GetElapsedTime(since);
        TimeSpan remaining = limit - heldFor;
        if (remaining <= TimeSpan.Zero)
            return new(since, heldFor, limit, TimeSpan.Zero);

        TimeSpan backoff = TimeSpan.FromSeconds(attempt < 5 ? 1 << attempt : 30);
        return new(since, heldFor, limit, remaining < backoff ? remaining : backoff);
    }

    // An intentional return spends one delivery attempt. Give the next attempt its own
    // budget so one expired deadline cannot exhaust the remaining attempts immediately.
    public void Settled(Guid messageId)
    {
        lock (_lock)
            _firstOutageFailures.Remove(messageId);
    }

    // A broker timeout can return a reply without counting a delivery, so the deadline
    // must survive a broker reconnect on this replica.
    private long GetOrRecordFirstOutageFailure(Guid messageId)
    {
        lock (_lock)
        {
            long now = timeProvider.GetTimestamp();
            if (
                _firstOutageFailures.TryGetValue(messageId, out long start)
                && timeProvider.GetElapsedTime(start, now) <= FiksArkivServiceTask.ArchiveReplyTimeout
            )
                return start;

            foreach (var (id, firstFailure) in _firstOutageFailures)
            {
                if (timeProvider.GetElapsedTime(firstFailure, now) > FiksArkivServiceTask.ArchiveReplyTimeout)
                    _firstOutageFailures.Remove(id);
            }
            _firstOutageFailures[messageId] = now;
            return now;
        }
    }
}
