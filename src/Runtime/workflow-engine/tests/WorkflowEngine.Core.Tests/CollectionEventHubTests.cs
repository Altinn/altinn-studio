using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using WorkflowEngine.Data;
using WorkflowEngine.Data.Repository;
using WorkflowEngine.Models;

namespace WorkflowEngine.Core.Tests;

public sealed class CollectionEventHubTests : IAsyncDisposable
{
    private static readonly CollectionId _collection = new("ns", "key");
    private static readonly TimeSpan _sweepInterval = TimeSpan.FromSeconds(5);

    private readonly RecordingTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly Mock<IEngineRepository> _repository = new();
    private readonly ConcurrentQueue<IReadOnlyList<CollectionId>> _reads = new();
    private readonly CollectionEventHub _hub;
    private int _version;

    public CollectionEventHubTests()
    {
        // Each read answers every requested collection with a snapshot whose UpdatedAt counts the reads
        _repository
            .Setup(r =>
                r.GetCollectionDetails(It.IsAny<IReadOnlyCollection<CollectionId>>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                (IReadOnlyCollection<CollectionId> collections, CancellationToken _) =>
                {
                    _reads.Enqueue([.. collections]);
                    var version = Interlocked.Increment(ref _version);
                    return collections.ToDictionary(c => c, c => Snapshot(c, version));
                }
            );

        _hub = CreateHub(maxBatchSize: 3, maxStreams: 4);
    }

    public async ValueTask DisposeAsync()
    {
        await _hub.StopAsync(CancellationToken.None);
        _hub.Dispose();
    }

    [Fact]
    public async Task TrySubscribe_DeliversTheFirstSnapshotThroughTheBatchedRead()
    {
        // Arrange
        await StartHub();

        // Act
        using var subscription = _hub.TrySubscribe(_collection);

        // Assert
        Assert.NotNull(subscription);
        Assert.Equal(_collection.Key, (await Next(subscription))?.Key);
        Assert.Equal([_collection], Assert.Single(_reads));
    }

    [Fact]
    public async Task MarkDirty_OnAWatchedCollection_DeliversAFreshSnapshot()
    {
        // Arrange
        await StartHub();
        using var subscription = _hub.TrySubscribe(_collection)!;
        var first = await Next(subscription);

        // Act
        _hub.MarkDirty(_collection);

        // Assert
        var second = await Next(subscription);
        Assert.True(second?.UpdatedAt > first?.UpdatedAt);
    }

    [Fact]
    public async Task MarkDirty_OnACollectionNobodyWatches_ReadsNothing()
    {
        // Arrange
        await StartHub();
        using var subscription = _hub.TrySubscribe(_collection)!;
        await Next(subscription);

        // Act
        _hub.MarkDirty(new CollectionId("ns", "unwatched"));
        _hub.MarkDirty(_collection);
        await Next(subscription);

        // Assert
        Assert.DoesNotContain(_reads, read => read.Contains(new CollectionId("ns", "unwatched")));
    }

    [Fact]
    public async Task DirtyCollections_AreReadInBatchesOfAtMostMaxBatchSize()
    {
        // Arrange
        var collections = Enumerable.Range(0, 4).Select(i => new CollectionId("ns", $"key-{i}")).ToList();
        var subscriptions = collections.Select(c => _hub.TrySubscribe(c)!).ToList();

        // Act
        await StartHub();
        foreach (var subscription in subscriptions)
            await Next(subscription);

        // Assert
        Assert.Equal([3, 1], _reads.Select(r => r.Count));
        Assert.Equal(collections, _reads.SelectMany(r => r));
        subscriptions.ForEach(s => s.Dispose());
    }

    [Fact]
    public async Task ChangedCollection_IsReadAheadOfTheSweptOnes_AndOnlyOnce()
    {
        // Arrange: the first read takes three of the four collections and leaves the last one dirty
        var collections = Enumerable.Range(0, 4).Select(i => new CollectionId("ns", $"key-{i}")).ToList();
        var subscriptions = collections.Select(c => _hub.TrySubscribe(c)!).ToList();
        var (started, gates) = GateReads(1);
        await StartHub();
        await WaitFor(started[0]);

        // Act: while that read is in flight a sweep marks all four, and a notification names the third
        _hub.MarkAllDirty();
        _hub.MarkDirty(collections[2]);
        gates[0].SetResult();
        await WaitForReads(3);

        // Assert
        Assert.Equal(
            [
                [collections[0], collections[1], collections[2]],
                [collections[3], collections[2], collections[0]],
                [collections[1]],
            ],
            _reads
        );
        subscriptions.ForEach(s => s.Dispose());
    }

    [Fact]
    public async Task SweptCollections_KeepAPlaceInABatchThatChangedOnesCouldFill()
    {
        // Arrange: the first read takes three of the four collections and leaves the last one dirty
        var collections = Enumerable.Range(0, 4).Select(i => new CollectionId("ns", $"key-{i}")).ToList();
        var subscriptions = collections.Select(c => _hub.TrySubscribe(c)!).ToList();
        var (started, gates) = GateReads(2);
        await StartHub();
        await WaitFor(started[0]);

        // Act: while each of the first two reads is in flight a sweep marks all four, and notifications name two
        _hub.MarkAllDirty();
        _hub.MarkDirty(collections[1]);
        _hub.MarkDirty(collections[2]);
        gates[0].SetResult();
        await WaitFor(started[1]);
        _hub.MarkAllDirty();
        _hub.MarkDirty(collections[3]);
        _hub.MarkDirty(collections[1]);
        gates[1].SetResult();
        await WaitForReads(4);

        // Assert: the second and the third read each leave a changed collection waiting and take a swept one
        Assert.Equal(
            [
                [collections[0], collections[1], collections[2]],
                [collections[3], collections[1], collections[0]],
                [collections[2], collections[3], collections[0]],
                [collections[1]],
            ],
            _reads
        );
        subscriptions.ForEach(s => s.Dispose());
    }

    [Fact]
    public async Task SweptCollections_TakeAQuarterOfABatchThatChangedOnesFill()
    {
        // Arrange: the first read takes twelve of the 24 collections and leaves the rest dirty
        using var hub = CreateHub(maxBatchSize: 12, maxStreams: 24);
        var collections = Enumerable.Range(0, 24).Select(i => new CollectionId("ns", $"key-{i}")).ToList();
        var subscriptions = collections.Select(c => hub.TrySubscribe(c)!).ToList();
        var (started, gates) = GateReads(1);
        await hub.StartAsync(TestContext.Current.CancellationToken);
        await WaitFor(started[0]);

        // Act: while that read is in flight a sweep marks the twelve it took
        hub.MarkAllDirty();
        gates[0].SetResult();
        await WaitForReads(2);

        // Assert
        Assert.Equal([.. collections[12..21], .. collections[0..3]], _reads.ElementAt(1));
        subscriptions.ForEach(s => s.Dispose());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirtyCollection_WhoseLastSubscriberLeaves_IsNotRead(bool markedBySweep)
    {
        // Arrange: both collections have had their first read, and the next read is in flight
        CollectionId left = new("ns", "left");
        var (started, gates) = GateReads(2);
        using var staying = _hub.TrySubscribe(_collection)!;
        var leaving = _hub.TrySubscribe(left)!;
        await StartHub();
        gates[0].SetResult();
        await Next(leaving);
        _hub.MarkDirty(_collection);
        await WaitFor(started[1]);

        // Act: both are marked, and one is left before the loop takes its next batch
        if (markedBySweep)
            _hub.MarkAllDirty();
        else
            _hub.MarkDirty(left);
        _hub.MarkDirty(_collection);
        leaving.Dispose();
        gates[1].SetResult();
        await WaitForReads(3);

        // Assert
        Assert.Equal([_collection], _reads.ElementAt(2));
    }

    [Fact]
    public async Task MarkDirty_WhileItsCollectionIsBeingRead_CausesAnotherRead()
    {
        // Arrange
        var (started, gates) = GateReads(2);
        await StartHub();
        using var subscription = _hub.TrySubscribe(_collection)!;
        await WaitFor(started[0]);

        // Act
        _hub.MarkDirty(_collection);
        gates[0].SetResult();
        var first = await Next(subscription);
        await WaitFor(started[1]);
        gates[1].SetResult();

        // Assert
        Assert.Equal(1, first?.UpdatedAt?.Second);
        Assert.Equal(2, (await Next(subscription))?.UpdatedAt?.Second);
    }

    [Fact]
    public async Task SlowSubscriber_GetsOnlyTheLatestSnapshot()
    {
        // Arrange
        await StartHub();
        using var slow = _hub.TrySubscribe(_collection)!;
        using var fast = _hub.TrySubscribe(_collection)!;
        await Next(fast);

        // Act
        for (int i = 0; i < 3; i++)
        {
            _hub.MarkDirty(_collection);
            await Next(fast);
        }

        // Assert
        var latest = await Next(slow);
        Assert.Equal(_version, latest?.UpdatedAt?.Second);
        await Assert.ThrowsAsync<TimeoutException>(() => Next(slow, TimeSpan.FromMilliseconds(200)));
    }

    [Fact]
    public async Task FailedRead_KeepsTheCollectionDirty_AndIsRetriedAfterABackoffThatDoublesUpToFiveSeconds()
    {
        // Arrange: each attempt notes how many delays the hub had asked its clock for before it
        var delaysBeforeAttempt = new ConcurrentQueue<int>();
        _repository
            .Setup(r =>
                r.GetCollectionDetails(It.IsAny<IReadOnlyCollection<CollectionId>>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                (IReadOnlyCollection<CollectionId> collections, CancellationToken _) =>
                {
                    delaysBeforeAttempt.Enqueue(_time.Delays.Count);
                    if (delaysBeforeAttempt.Count <= 4)
                        throw new InvalidOperationException("database unavailable");
                    return collections.ToDictionary(c => c, c => Snapshot(c, version: 1));
                }
            );
        await StartHub();
        var subscription = _hub.TrySubscribe(_collection)!;
        var retried = Next(subscription, TimeSpan.FromSeconds(30));

        // Act: the steps are shorter than the sweep interval, so the first retry is not the sweep's doing
        await AdvanceUntilCompleted(retried, step: TimeSpan.FromSeconds(1));

        // Assert: between two attempts the hub waits once, for the backoff. Had it let go of the collection, it
        // would wait for the sweep as well.
        Assert.Equal(_collection.Key, (await retried)?.Key);
        var delays = _time.Delays.ToArray();
        var attempts = delaysBeforeAttempt.Take(5).ToArray();
        Assert.Equal(
            new double[][] { [1], [2], [4], [5] },
            attempts.Zip(attempts.Skip(1), (before, after) => delays[before..after].Select(d => d.TotalSeconds))
        );
        subscription.Dispose();
    }

    [Fact]
    public async Task Sweep_RereadsEveryWatchedCollection_ChangedOrNot()
    {
        // Arrange
        using var subscription = _hub.TrySubscribe(_collection)!;
        await StartHub();
        await Next(subscription);
        await WaitFor(_time.FirstTimerCreated);

        // Act
        _time.Advance(_sweepInterval);

        // Assert
        Assert.Equal(2, (await Next(subscription))?.UpdatedAt?.Second);
    }

    [Fact]
    public async Task Sweep_KeepsItsInterval_WhenTheWallClockIsSetBack()
    {
        // Arrange
        using var subscription = _hub.TrySubscribe(_collection)!;
        await StartHub();
        await Next(subscription);
        await WaitFor(_time.FirstTimerCreated);

        // Act
        _time.WallClockSetBack = TimeSpan.FromDays(1);
        _time.Advance(_sweepInterval);

        // Assert
        Assert.Equal(2, (await Next(subscription))?.UpdatedAt?.Second);
    }

    [Fact]
    public async Task MissingCollection_EndsTheSubscription()
    {
        // Arrange
        _repository
            .Setup(r =>
                r.GetCollectionDetails(It.IsAny<IReadOnlyCollection<CollectionId>>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new Dictionary<CollectionId, WorkflowCollectionDetailResponse>());
        await StartHub();

        // Act
        using var subscription = _hub.TrySubscribe(_collection)!;

        // Assert
        Assert.Null(await Next(subscription));
    }

    [Fact]
    public async Task LastUnsubscribe_StopsReadingTheCollection()
    {
        // Arrange
        await StartHub();
        var first = _hub.TrySubscribe(_collection)!;
        var second = _hub.TrySubscribe(_collection)!;
        await Next(second);

        // Act
        first.Dispose();
        _hub.MarkDirty(_collection);
        var readWhileOneRemains = await Next(second);
        second.Dispose();
        var readsAfterTheLast = _reads.Count;
        _hub.MarkDirty(_collection);
        await Task.Delay(200, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(readWhileOneRemains);
        Assert.Equal(readsAfterTheLast, _reads.Count);
    }

    [Fact]
    public async Task FirstSnapshot_ComesFromAReadThatStartedAfterTheSubscription()
    {
        // Arrange
        var (started, gates) = GateReads(2);
        await StartHub();
        using var early = _hub.TrySubscribe(_collection)!;
        await WaitFor(started[0]);

        // Act: the late subscriber joins while the first read is in flight
        var late = _hub.TrySubscribe(_collection)!;
        gates[0].SetResult();
        var earlyFirst = await Next(early);
        await WaitFor(started[1]);
        var lateFirst = Next(late);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        var lateHadNoSnapshotFromTheFirstRead = !lateFirst.IsCompleted;
        gates[1].SetResult();

        // Assert
        Assert.Equal(1, earlyFirst?.UpdatedAt?.Second);
        Assert.True(lateHadNoSnapshotFromTheFirstRead);
        Assert.Equal(2, (await lateFirst)?.UpdatedAt?.Second);
        late.Dispose();
    }

    [Fact]
    public void TrySubscribe_AtMaxStreams_IsRefused_UntilOneLeaves()
    {
        // Arrange
        var subscriptions = Enumerable.Range(0, 4).Select(i => _hub.TrySubscribe(new("ns", $"key-{i}"))!).ToList();

        // Act
        var refused = _hub.TrySubscribe(_collection);
        subscriptions[0].Dispose();
        using var admitted = _hub.TrySubscribe(_collection);

        // Assert
        Assert.Null(refused);
        Assert.NotNull(admitted);
        subscriptions.ForEach(s => s.Dispose());
    }

    private CollectionEventHub CreateHub(int maxBatchSize, int maxStreams)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_repository.Object);
        var provider = services.BuildServiceProvider();

        var settings = new EngineSettings
        {
            DefaultStepCommandTimeout = TimeSpan.FromSeconds(30),
            MaxStepCommandTimeout = TimeSpan.FromHours(2),
            DefaultStepRetryStrategy = RetryStrategy.None(),
            DatabaseCommandTimeout = TimeSpan.FromSeconds(10),
            DatabaseRetryStrategy = RetryStrategy.None(),
            MetricsCollectionInterval = TimeSpan.FromSeconds(5),
            MaxWorkflowsPerRequest = 100,
            MaxStepsPerWorkflow = 50,
            MaxLabels = 50,
            HeartbeatInterval = TimeSpan.FromSeconds(3),
            StaleWorkflowThreshold = TimeSpan.FromSeconds(15),
            MaxReclaimCount = 3,
            CollectionEvents = new CollectionEventSettings
            {
                MaxBatchSize = maxBatchSize,
                SweepInterval = _sweepInterval,
                MaxStreams = maxStreams,
            },
        };

        return new CollectionEventHub(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(settings),
            _time,
            NullLogger<CollectionEventHub>.Instance
        );
    }

    /// <summary>
    /// Makes the first <paramref name="count"/> reads signal when they start and wait for their gate, so a test
    /// decides what happens while each read is in flight.
    /// </summary>
    private (TaskCompletionSource[] Started, TaskCompletionSource[] Gates) GateReads(int count)
    {
        var started = Enumerable.Range(0, count).Select(_ => new TaskCompletionSource()).ToArray();
        var gates = Enumerable.Range(0, count).Select(_ => new TaskCompletionSource()).ToArray();
        _repository
            .Setup(r =>
                r.GetCollectionDetails(It.IsAny<IReadOnlyCollection<CollectionId>>(), It.IsAny<CancellationToken>())
            )
            .Returns(
                async (IReadOnlyCollection<CollectionId> collections, CancellationToken cancellationToken) =>
                {
                    _reads.Enqueue([.. collections]);
                    var version = Interlocked.Increment(ref _version);
                    if (version <= count)
                    {
                        started[version - 1].TrySetResult();
                        await gates[version - 1].Task.WaitAsync(cancellationToken);
                    }
                    return (IReadOnlyDictionary<CollectionId, WorkflowCollectionDetailResponse>)
                        collections.ToDictionary(c => c, c => Snapshot(c, version));
                }
            );
        return (started, gates);
    }

    private static Task WaitFor(TaskCompletionSource started) =>
        started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    private async Task WaitForReads(int count)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (_reads.Count < count)
            await Task.Delay(10, deadline.Token);
    }

    private Task StartHub() => _hub.StartAsync(TestContext.Current.CancellationToken);

    /// <summary>
    /// Moves time on in steps until <paramref name="task"/> ends. The hub arms a delay only when it gets to it, so
    /// one step could come before the delay it is meant to end.
    /// </summary>
    private async Task AdvanceUntilCompleted(Task task, TimeSpan step)
    {
        while (!task.IsCompleted)
        {
            _time.Advance(step);
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private static async Task<WorkflowCollectionDetailResponse?> Next(
        CollectionEventSubscription subscription,
        TimeSpan? timeout = null
    ) =>
        await subscription
            .Next()
            .AsTask()
            .WaitAsync(timeout ?? TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    /// <summary>A snapshot whose <c>UpdatedAt</c> second is the number of the read that produced it.</summary>
    private static WorkflowCollectionDetailResponse Snapshot(CollectionId collection, int version) =>
        new()
        {
            Key = collection.Key,
            Namespace = collection.Namespace,
            Heads = [],
            CreatedAt = DateTimeOffset.UnixEpoch,
            UpdatedAt = DateTimeOffset.UnixEpoch.AddSeconds(version),
        };

    /// <summary>Records the length of every delay the hub asks for.</summary>
    private sealed class RecordingTimeProvider(DateTimeOffset now) : FakeTimeProvider(now)
    {
        public ConcurrentQueue<TimeSpan> Delays { get; } = new();

        // With a subscription in place before startup, the first timer is the sweep after the initial read.
        public TaskCompletionSource FirstTimerCreated { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>How far the wall clock has been set back. Timers and timestamps do not follow it.</summary>
        public TimeSpan WallClockSetBack { get; set; }

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() - WallClockSetBack;

        public override long GetTimestamp() => base.GetUtcNow().Ticks;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delays.Enqueue(dueTime);
            var timer = base.CreateTimer(callback, state, dueTime, period);
            FirstTimerCreated.TrySetResult();
            return timer;
        }
    }
}
