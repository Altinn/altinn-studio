using System.Runtime.CompilerServices;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Internal.WorkflowEngine.Http;

/// <summary>
/// Follows one workflow collection's event stream across attempts, each through
/// <see cref="IWorkflowEngineClient.StreamCollectionEvents"/>. It opens the stream again whenever it is refused,
/// breaks or ends, and after its first silence.
/// </summary>
internal sealed class CollectionEventFollower(
    IWorkflowEngineClient client,
    string ns,
    string collectionKey,
    TimeProvider timeProvider,
    ILogger logger
)
{
    // The engine sends a snapshot at least once per sweep, 5 seconds by default, so the limit leaves room for two
    // missed sweeps
    private static readonly TimeSpan _silenceLimit = TimeSpan.FromSeconds(15);

    // A new stream gets past a hung replica or connection. A second silence points at what every replica shares, such
    // as the database, which keeps a new stream as silent as the old one.
    private const int MaxSilences = 2;

    // The cap bounds how late a refused wait sees a slot that has freed up
    private static readonly TimeSpan _firstRetryDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan _maxRetryDelay = TimeSpan.FromSeconds(2);

    private enum ReadOutcome
    {
        Snapshot,
        Ended,
        Failed,
    }

    /// <summary>The attempts that could not be opened, broke or fell silent.</summary>
    public int FailedAttempts { get; private set; }

    /// <summary>What went wrong in the last failed attempt.</summary>
    public Exception? LastFailure { get; private set; }

    private int _silences;

    /// <summary>
    /// The collection's snapshots from every attempt in turn. Canceling <paramref name="cancellationToken"/> ends the
    /// sequence instead of throwing, and so does the stream's second silence.
    /// </summary>
    public async IAsyncEnumerable<WorkflowCollectionDetailResponse> Follow(
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        int attemptsSinceReset = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            bool delivered = false;
            ReadOutcome last;
            using (var silence = new CancellationTokenSource(_silenceLimit, timeProvider))
            using (var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, silence.Token))
            {
                IAsyncEnumerator<WorkflowCollectionDetailResponse> events = client
                    .StreamCollectionEvents(ns, collectionKey, attempt.Token)
                    .GetAsyncEnumerator(attempt.Token);
                try
                {
                    while ((last = await ReadNext(events, silence, cancellationToken)) == ReadOutcome.Snapshot)
                    {
                        delivered = true;

                        // The time the caller spends on a snapshot is not the stream's silence
                        silence.CancelAfter(Timeout.InfiniteTimeSpan);
                        yield return events.Current;
                        silence.CancelAfter(_silenceLimit);
                    }
                }
                finally
                {
                    await events.DisposeAsync();
                }
            }

            if (_silences == MaxSilences)
            {
                yield break;
            }

            // A stream that breaks after a snapshot most likely lost its engine replica, so the next attempt goes out
            // soon. An end the engine made keeps the delays growing: a settled stream ends again at once for as long
            // as the wait cannot decide, and a replica that stops in an orderly way looks the same from here.
            attemptsSinceReset = delivered && last == ReadOutcome.Failed ? 1 : attemptsSinceReset + 1;
            try
            {
                await Task.Delay(RetryDelay(attemptsSinceReset), timeProvider, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                yield break;
            }
        }
    }

    private async ValueTask<ReadOutcome> ReadNext(
        IAsyncEnumerator<WorkflowCollectionDetailResponse> events,
        CancellationTokenSource silence,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await events.MoveNextAsync() ? ReadOutcome.Snapshot : ReadOutcome.Ended;
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            return ReadOutcome.Ended;
        }
        catch (OperationCanceledException exception) when (silence.IsCancellationRequested)
        {
            _silences++;
            RecordFailure(new TimeoutException("The stream sent no event within the silence limit.", exception));
            return ReadOutcome.Failed;
        }
        catch (Exception exception)
        {
            RecordFailure(exception);
            return ReadOutcome.Failed;
        }
    }

    private void RecordFailure(Exception exception)
    {
        FailedAttempts++;
        LastFailure = exception;
        // The collection key is the instance GUID
        logger.LogDebug(
            exception,
            "An attempt to follow the event stream of the workflow collection of instance {altinn.instance.guid} "
                + "failed.",
            collectionKey
        );
    }

    private static TimeSpan RetryDelay(int attemptsSinceReset)
    {
        TimeSpan ceiling = _firstRetryDelay * Math.Pow(2, Math.Min(attemptsSinceReset - 1, 10));
        if (ceiling > _maxRetryDelay)
        {
            ceiling = _maxRetryDelay;
        }

        return ceiling * (1 - (Random.Shared.NextDouble() / 2));
    }
}
