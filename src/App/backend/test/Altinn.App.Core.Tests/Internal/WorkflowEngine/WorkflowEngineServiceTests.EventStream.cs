using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Process;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine;

public partial class WorkflowEngineServiceTests
{
    public enum StreamFault
    {
        NotServed,
        AtCapacity,
        Unreachable,
        BreaksMidStream,
        EndsUnsettled,
        SilentFromTheStart,
        SilentAfterTheFirstEvent,
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_OnCompletedHeads_SucceedsWithoutListing()
    {
        // Arrange
        var wait = ArrangeWait(PersistentItemStatus.Completed);
        wait.StreamsSnapshots(PersistentItemStatus.Processing, PersistentItemStatus.Completed);

        // Act
        ProcessNextWorkflowResult result = await wait.Run();

        // Assert
        Assert.Null(result.Failure);
        Assert.False(result.Parked);
        wait.VerifyListed(Times.Never());
    }

    [Theory]
    [InlineData(nameof(PersistentItemStatus.Failed))]
    [InlineData(nameof(PersistentItemStatus.Canceled))]
    [InlineData(nameof(PersistentItemStatus.DependencyFailed))]
    [InlineData(nameof(PersistentItemStatus.Abandoned))]
    public async Task ResumeAndWaitForWorkflow_OnAnUnsuccessfulHead_ReportsTheListedChainsFailure(string status)
    {
        // Arrange
        var headStatus = Enum.Parse<PersistentItemStatus>(status);
        var wait = ArrangeWait(headStatus);
        wait.StreamsSnapshots(headStatus);

        // Act
        ProcessNextWorkflowResult result = await wait.Run();

        // Assert
        Assert.NotNull(result.Failure);
        Assert.Equal(
            JsonSerializer.Serialize(WorkflowEngineService.BuildWorkflowFailure(wait.Chain)),
            JsonSerializer.Serialize(result.Failure.WorkflowFailure)
        );
        wait.VerifyListed(Times.Once());
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_WhenTheListShowsTheChainActiveAfterASettledSnapshot_OpensTheStreamAgain()
    {
        // Arrange: the list is read after the heads, and a resume came in between
        var wait = ArrangeWait(PersistentItemStatus.Failed);
        wait.Client.SetupSequence(c =>
                c.ListWorkflows(
                    Namespace,
                    wait.CollectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([wait.Chain[0] with { OverallStatus = PersistentItemStatus.Processing }])
            .ReturnsAsync(wait.Chain);
        wait.StreamsSnapshots(PersistentItemStatus.Failed);

        // Act
        ProcessNextWorkflowResult result = await wait.Run();

        // Assert
        Assert.Equal(WorkflowFailureKind.StepFailed, result.Failure?.WorkflowFailure.Kind);
        wait.Client.Verify(
            c => c.StreamCollectionEvents(Namespace, wait.CollectionKey, It.IsAny<CancellationToken>()),
            Times.Exactly(2)
        );
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_OnAHeldHeadWhileTheSegmentBeforeItRuns_KeepsWaiting()
    {
        // Arrange: a receive workflow is Held from its enqueue, and heads the chain while the segment before it
        // finishes its last step
        var wait = ArrangeWait(PersistentItemStatus.Completed);
        WorkflowStatusResponse receiver = CreateWorkflowStatus(
            wait.Chain[0].CreatedAt.AddSeconds(1),
            PersistentItemStatus.Held,
            steps: [CreateStep(ExecuteServiceTask.Key, PersistentItemStatus.Enqueued)]
        );
        wait.Client.SetupSequence(c =>
                c.ListWorkflows(
                    Namespace,
                    wait.CollectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([wait.Chain[0] with { OverallStatus = PersistentItemStatus.Processing }, receiver])
            .ReturnsAsync([wait.Chain[0], receiver]);
        wait.StreamsSnapshots(PersistentItemStatus.Held, PersistentItemStatus.Held);

        // Act
        ProcessNextWorkflowResult result = await wait.Run();

        // Assert
        Assert.True(result.Parked);
        wait.VerifyListed(Times.Exactly(2));
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_WhenDecidingASnapshotFails_FailsWithoutOpeningTheStreamAgain()
    {
        // Arrange
        var wait = ArrangeWait(PersistentItemStatus.Failed);
        wait.StreamsSnapshots(PersistentItemStatus.Failed);
        wait.Client.Setup(c =>
                c.ListWorkflows(
                    Namespace,
                    wait.CollectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new HttpRequestException("Server error", null, HttpStatusCode.InternalServerError));

        // Act
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => wait.Run());

        // Assert
        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
        wait.Client.Verify(
            c => c.StreamCollectionEvents(Namespace, wait.CollectionKey, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_WhenTheTimeLimitRunsOutWhileASnapshotIsDecided_DecidesIt()
    {
        // Arrange: listing the chain takes longer than the whole time limit
        var wait = ArrangeWait(PersistentItemStatus.Failed);
        wait.Service.WorkflowWaitTimeoutMs = 1_000;
        wait.StreamsSnapshots(PersistentItemStatus.Failed);
        wait.Client.Setup(c =>
                c.ListWorkflows(
                    Namespace,
                    wait.CollectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                async (
                    string _,
                    string? _,
                    Dictionary<string, string>? _,
                    IReadOnlyList<PersistentItemStatus>? _,
                    CancellationToken ct
                ) =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), wait.Time, ct);
                    return wait.Chain;
                }
            );

        // Act
        ProcessNextWorkflowResult result = await wait.Run();

        // Assert
        Assert.Equal(WorkflowFailureKind.StepFailed, result.Failure?.WorkflowFailure.Kind);
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_WhileASnapshotIsDecided_DoesNotCountTheTimeAsSilence()
    {
        // Arrange: listing the chain after the first snapshot takes longer than the silence limit
        var wait = ArrangeWait(PersistentItemStatus.Failed);
        int lists = 0;
        wait.Client.Setup(c =>
                c.ListWorkflows(
                    Namespace,
                    wait.CollectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                async (
                    string _,
                    string? _,
                    Dictionary<string, string>? _,
                    IReadOnlyList<PersistentItemStatus>? _,
                    CancellationToken ct
                ) =>
                {
                    if (++lists > 1)
                        return wait.Chain;

                    await Task.Delay(TimeSpan.FromSeconds(20), wait.Time, ct);
                    return [wait.Chain[0] with { OverallStatus = PersistentItemStatus.Processing }];
                }
            );
        int opened = 0;
        wait.Client.Setup(c => c.StreamCollectionEvents(Namespace, wait.CollectionKey, It.IsAny<CancellationToken>()))
            .Returns(
                (string _, string _, CancellationToken ct) =>
                {
                    opened++;
                    return TwoSnapshots(ct);
                }
            );

        // Act
        ProcessNextWorkflowResult result = await wait.Run();

        // Assert
        Assert.Equal(WorkflowFailureKind.StepFailed, result.Failure?.WorkflowFailure.Kind);
        Assert.Equal(1, opened);

        async IAsyncEnumerable<WorkflowCollectionDetailResponse> TwoSnapshots(
            [EnumeratorCancellation] CancellationToken cancellationToken
        )
        {
            yield return wait.Snapshot(PersistentItemStatus.Failed);
            await Task.Delay(TimeSpan.FromSeconds(1), wait.Time, cancellationToken);
            yield return wait.Snapshot(PersistentItemStatus.Failed);
        }
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_WhenCallingTheClientThrows_FailsWithoutOpeningTheStreamAgain()
    {
        // Arrange: the client's stream is an iterator that throws only once read, so a throw at the call is a bug
        var wait = ArrangeWait(PersistentItemStatus.Completed);
        wait.Client.Setup(c => c.StreamCollectionEvents(Namespace, wait.CollectionKey, It.IsAny<CancellationToken>()))
            .Throws(new InvalidOperationException("Not set up"));

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => wait.Run());

        // Assert
        Assert.Equal("Not set up", exception.Message);
        wait.Client.Verify(
            c => c.StreamCollectionEvents(Namespace, wait.CollectionKey, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Theory]
    [InlineData(StreamFault.NotServed)]
    [InlineData(StreamFault.AtCapacity)]
    [InlineData(StreamFault.Unreachable)]
    [InlineData(StreamFault.BreaksMidStream)]
    [InlineData(StreamFault.EndsUnsettled)]
    [InlineData(StreamFault.SilentFromTheStart)]
    [InlineData(StreamFault.SilentAfterTheFirstEvent)]
    public async Task ResumeAndWaitForWorkflow_WhenAStreamAttemptEndsUndecided_OpensTheStreamAgain(StreamFault fault)
    {
        // Arrange
        var wait = ArrangeWait(PersistentItemStatus.Failed);
        ProcessNextWorkflowResult decidedOnTheFirstAttempt = await wait.StreamsSnapshots(PersistentItemStatus.Failed)
            .Run();
        wait.Client.Invocations.Clear();
        int attempts = 0;
        wait.Client.Setup(c => c.StreamCollectionEvents(Namespace, wait.CollectionKey, It.IsAny<CancellationToken>()))
            .Returns(
                (string _, string _, CancellationToken ct) =>
                    ++attempts == 1
                        ? FaultyStream(fault, wait.CollectionKey, wait.WorkflowId, ct)
                        : new[] { wait.Snapshot(PersistentItemStatus.Failed) }.ToAsyncEnumerable()
            );

        // Act
        ProcessNextWorkflowResult decidedOnTheSecondAttempt = await wait.Run();

        // Assert
        Assert.Equal(2, attempts);
        Assert.Equal(
            JsonSerializer.Serialize(decidedOnTheFirstAttempt),
            JsonSerializer.Serialize(decidedOnTheSecondAttempt)
        );
    }

    [Theory]
    [InlineData(true, 14, 1)]
    [InlineData(true, 16, 2)]
    [InlineData(false, 14, 1)]
    [InlineData(false, 16, 2)]
    public async Task ResumeAndWaitForWorkflow_OpensTheStreamAgainOnlyAfterFifteenSilentSeconds(
        bool beforeTheFirstEvent,
        int silentSeconds,
        int attempts
    )
    {
        // Arrange
        var wait = ArrangeWait(PersistentItemStatus.Completed);
        int opened = 0;
        wait.Client.Setup(c => c.StreamCollectionEvents(Namespace, wait.CollectionKey, It.IsAny<CancellationToken>()))
            .Returns(
                (string _, string _, CancellationToken ct) =>
                    ++opened == 1
                        ? SettlesAfter(TimeSpan.FromSeconds(silentSeconds), ct)
                        : new[] { wait.Snapshot(PersistentItemStatus.Completed) }.ToAsyncEnumerable()
            );

        // Act
        ProcessNextWorkflowResult result = await wait.Run();

        // Assert
        Assert.Null(result.Failure);
        Assert.Equal(attempts, opened);

        async IAsyncEnumerable<WorkflowCollectionDetailResponse> SettlesAfter(
            TimeSpan silence,
            [EnumeratorCancellation] CancellationToken cancellationToken
        )
        {
            if (!beforeTheFirstEvent)
            {
                yield return wait.Snapshot(PersistentItemStatus.Processing);
            }

            await Task.Delay(silence, wait.Time, cancellationToken);
            yield return wait.Snapshot(PersistentItemStatus.Completed);
        }
    }

    [Theory]
    [InlineData(StreamFault.SilentFromTheStart)]
    [InlineData(StreamFault.SilentAfterTheFirstEvent)]
    public async Task ResumeAndWaitForWorkflow_WhenTheStreamFallsSilentTwice_EndsWithTheTimeoutResult(StreamFault fault)
    {
        // Arrange: the chain still runs, and a third stream would settle it
        var wait = ArrangeWait(PersistentItemStatus.Processing);
        int opened = 0;
        wait.Client.Setup(c => c.StreamCollectionEvents(Namespace, wait.CollectionKey, It.IsAny<CancellationToken>()))
            .Returns(
                (string _, string _, CancellationToken ct) =>
                    ++opened <= 2
                        ? FaultyStream(fault, wait.CollectionKey, wait.WorkflowId, ct)
                        : new[] { wait.Snapshot(PersistentItemStatus.Completed) }.ToAsyncEnumerable()
            );
        DateTimeOffset startedAt = wait.Time.GetUtcNow();

        // Act
        ProcessNextWorkflowResult result = await wait.Run();

        // Assert
        Assert.Equal(WorkflowFailureKind.Timeout, result.Failure?.WorkflowFailure.Kind);
        Assert.Equal(2, opened);
        Assert.InRange(wait.Time.GetUtcNow() - startedAt, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(31));
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_WhileAttemptsAreRefused_BacksOffDoublingToAJitteredCap()
    {
        // Arrange: eight refusals, then a settled stream
        var wait = ArrangeWait(PersistentItemStatus.Completed);
        var attemptedAt = new List<DateTimeOffset>();
        wait.Client.Setup(c => c.StreamCollectionEvents(Namespace, wait.CollectionKey, It.IsAny<CancellationToken>()))
            .Returns(
                (string _, string _, CancellationToken ct) =>
                {
                    attemptedAt.Add(wait.Time.GetUtcNow());
                    return attemptedAt.Count == 9
                        ? new[] { wait.Snapshot(PersistentItemStatus.Completed) }.ToAsyncEnumerable()
                        : FaultyStream(StreamFault.AtCapacity, wait.CollectionKey, wait.WorkflowId, ct);
                }
            );

        // Act
        ProcessNextWorkflowResult result = await wait.Run();

        // Assert
        Assert.Null(result.Failure);
        TimeSpan[] delays = [.. attemptedAt.Zip(attemptedAt.Skip(1), (earlier, later) => later - earlier)];
        int[] ceilingsMs = [100, 200, 400, 800, 1_600, 2_000, 2_000, 2_000];
        Assert.Equal(ceilingsMs.Length, delays.Length);
        for (int i = 0; i < delays.Length; i++)
        {
            Assert.InRange(
                delays[i],
                TimeSpan.FromMilliseconds(ceilingsMs[i] / 2.0),
                TimeSpan.FromMilliseconds(ceilingsMs[i])
            );
        }
        Assert.True(delays[5..].Distinct().Count() > 1, "Delays at the cap carry no jitter");
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_AfterAStreamThatBreaksAfterASnapshot_StartsTheBackoffOver()
    {
        // Arrange: three refusals, a stream that sends a snapshot and breaks, then a settled stream
        var wait = ArrangeWait(PersistentItemStatus.Completed);
        var attemptedAt = new List<DateTimeOffset>();
        wait.Client.Setup(c => c.StreamCollectionEvents(Namespace, wait.CollectionKey, It.IsAny<CancellationToken>()))
            .Returns(
                (string _, string _, CancellationToken ct) =>
                {
                    attemptedAt.Add(wait.Time.GetUtcNow());
                    return attemptedAt.Count switch
                    {
                        4 => FaultyStream(StreamFault.BreaksMidStream, wait.CollectionKey, wait.WorkflowId, ct),
                        5 => new[] { wait.Snapshot(PersistentItemStatus.Completed) }.ToAsyncEnumerable(),
                        _ => FaultyStream(StreamFault.AtCapacity, wait.CollectionKey, wait.WorkflowId, ct),
                    };
                }
            );

        // Act
        await wait.Run();

        // Assert: the doubling backoff would have reached 800 ms
        Assert.InRange(attemptedAt[4] - attemptedAt[3], TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_WhileSettledHeadsHideAnActiveChain_OpensTheStreamNoFasterThanTheBackoff()
    {
        // Arrange: every stream ends after a settled snapshot, and every list shows the chain still running
        var wait = ArrangeWait(PersistentItemStatus.Processing);
        wait.Service.WorkflowWaitTimeoutMs = 20_000;
        int opened = 0;
        wait.Client.Setup(c => c.StreamCollectionEvents(Namespace, wait.CollectionKey, It.IsAny<CancellationToken>()))
            .Returns(
                (string _, string _, CancellationToken _) =>
                {
                    opened++;
                    return new[] { wait.Snapshot(PersistentItemStatus.DependencyFailed) }.ToAsyncEnumerable();
                }
            );

        // Act
        ProcessNextWorkflowResult result = await wait.Run();

        // Assert: delays of at least 50, 100, 200, 400 and 800 ms, then at least a second each
        Assert.Equal(WorkflowFailureKind.Timeout, result.Failure?.WorkflowFailure.Kind);
        Assert.InRange(opened, 2, 24);
    }

    [Theory]
    [InlineData(StreamFault.AtCapacity)]
    [InlineData(StreamFault.EndsUnsettled)]
    public async Task ResumeAndWaitForWorkflow_WhileEveryAttemptEndsUndecided_EndsAtTheBudgetWithTheTimeoutResult(
        StreamFault fault
    )
    {
        // Arrange
        var wait = ArrangeWait(PersistentItemStatus.Processing);
        wait.Service.WorkflowWaitTimeoutMs = 8_000;
        wait.Client.Setup(c => c.StreamCollectionEvents(Namespace, wait.CollectionKey, It.IsAny<CancellationToken>()))
            .Returns(
                (string _, string _, CancellationToken ct) =>
                    FaultyStream(fault, wait.CollectionKey, wait.WorkflowId, ct)
            );
        DateTimeOffset startedAt = wait.Time.GetUtcNow();

        // Act
        ProcessNextWorkflowResult result = await wait.Run();

        // Assert
        Assert.Equal(WorkflowFailureKind.Timeout, result.Failure?.WorkflowFailure.Kind);
        Assert.True(result.Failure?.ProcessStateCommitted);
        Assert.Equal(TimeSpan.FromSeconds(8), wait.Time.GetUtcNow() - startedAt);
        wait.Client.Verify(
            c => c.StreamCollectionEvents(Namespace, wait.CollectionKey, It.IsAny<CancellationToken>()),
            Times.AtLeast(5)
        );
    }

    [Theory]
    [InlineData(StreamFault.AtCapacity)]
    [InlineData(StreamFault.SilentFromTheStart)]
    public async Task ResumeAndWaitForWorkflow_WhenTheCallerCancels_EndsAtOnce(StreamFault fault)
    {
        // Arrange: the caller cancels 20 ms in, while a refused wait is in its first delay and a silent one in its
        // first attempt
        var wait = ArrangeWait(PersistentItemStatus.Completed);
        wait.Client.Setup(c => c.StreamCollectionEvents(Namespace, wait.CollectionKey, It.IsAny<CancellationToken>()))
            .Returns(
                (string _, string _, CancellationToken ct) =>
                    FaultyStream(fault, wait.CollectionKey, wait.WorkflowId, ct)
            );
        using var cancellation = new CancellationTokenSource();
        using ITimer cancelsSoon = wait.Time.CreateTimer(
            _ => cancellation.Cancel(),
            null,
            TimeSpan.FromMilliseconds(20),
            Timeout.InfiniteTimeSpan
        );
        DateTimeOffset startedAt = wait.Time.GetUtcNow();

        // Act
        Exception? exception = await Record.ExceptionAsync(() => wait.Run(cancellation.Token));

        // Assert
        Assert.IsAssignableFrom<OperationCanceledException>(exception);
        Assert.Equal(TimeSpan.FromMilliseconds(20), wait.Time.GetUtcNow() - startedAt);
        wait.Client.Verify(
            c => c.StreamCollectionEvents(Namespace, wait.CollectionKey, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Theory]
    [InlineData(true, LogLevel.Information)]
    [InlineData(false, LogLevel.Warning)]
    public async Task ResumeAndWaitForWorkflow_WithFailedAttempts_LogsOneLineWithTheirNumberAndTheLastFailure(
        bool decided,
        LogLevel level
    )
    {
        // Arrange: refusals, then a settled stream unless every attempt is refused until the time limit
        var logger = new FakeLogger<WorkflowEngineService>();
        var wait = ArrangeWait(PersistentItemStatus.Completed, logger);
        wait.Service.WorkflowWaitTimeoutMs = 8_000;
        int refused = 0;
        wait.Client.Setup(c => c.StreamCollectionEvents(Namespace, wait.CollectionKey, It.IsAny<CancellationToken>()))
            .Returns(
                (string _, string _, CancellationToken ct) =>
                {
                    if (decided && refused == 2)
                        return new[] { wait.Snapshot(PersistentItemStatus.Completed) }.ToAsyncEnumerable();

                    refused++;
                    return FaultyStream(StreamFault.AtCapacity, wait.CollectionKey, wait.WorkflowId, ct);
                }
            );

        // Act
        await wait.Run();

        // Assert
        FakeLogRecord record = Assert.Single(logger.Collector.GetSnapshot(), record => record.Level > LogLevel.Debug);
        Assert.Equal(level, record.Level);
        Assert.Equal(
            refused.ToString(CultureInfo.InvariantCulture),
            record.StructuredState!.Single(pair => pair.Key == "FailedAttempts").Value
        );
        Assert.Equal("Too many requests", record.StructuredState!.Single(pair => pair.Key == "LastFailure").Value);
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_AfterStreamsTheEngineEnded_LogsNoFailedAttempts()
    {
        // Arrange: the first stream ends after a settled snapshot that the list cannot decide yet
        var logger = new FakeLogger<WorkflowEngineService>();
        var wait = ArrangeWait(PersistentItemStatus.Failed, logger);
        wait.Client.SetupSequence(c =>
                c.ListWorkflows(
                    Namespace,
                    wait.CollectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([wait.Chain[0] with { OverallStatus = PersistentItemStatus.Processing }])
            .ReturnsAsync(wait.Chain);
        wait.StreamsSnapshots(PersistentItemStatus.Failed);

        // Act
        await wait.Run();

        // Assert
        Assert.DoesNotContain(logger.Collector.GetSnapshot(), record => record.Level > LogLevel.Debug);
    }

    /// <summary>
    /// A resume wait on one workflow whose chain, once the wait lists it, has <paramref name="chainStatus"/> and a
    /// committed process state.
    /// </summary>
    private static EventStreamWait ArrangeWait(
        PersistentItemStatus chainStatus,
        ILogger<WorkflowEngineService>? logger = null
    )
    {
        Guid workflowId = Guid.NewGuid();
        Instance instance = CreateInstance(Guid.NewGuid());
        string collectionKey = new InstanceIdentifier(instance).InstanceGuid.ToString();
        IReadOnlyList<WorkflowStatusResponse> chain =
        [
            CreateWorkflowStatus(
                DateTimeOffset.UtcNow,
                chainStatus,
                databaseId: workflowId,
                steps:
                [
                    CreateStep(CommitProcessState.Key, PersistentItemStatus.Completed),
                    CreateStep(ExecuteServiceTask.Key, chainStatus),
                ]
            ),
        ];

        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.ResumeWorkflow(Namespace, workflowId, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResumeWorkflowResponse(workflowId, DateTimeOffset.UtcNow, []));
        client
            .Setup(c =>
                c.ListWorkflows(
                    Namespace,
                    collectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(chain);

        var instanceClient = new Mock<IInstanceClientWithStorageMetadata>(MockBehavior.Strict);
        instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    instance,
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceWithStorageMetadata(instance, new StorageVersionMetadata(2, 1)));

        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var service = new WorkflowEngineService(
            processNextRequestFactory: null!,
            client.Object,
            instanceClient.Object,
            new AppIdentifier(Org, App),
            logger ?? NullLogger<WorkflowEngineService>.Instance,
            time
        );

        return new EventStreamWait(client, service, instance, workflowId, collectionKey, chain, time);
    }

    private sealed record EventStreamWait(
        Mock<IWorkflowEngineClient> Client,
        WorkflowEngineService Service,
        Instance Instance,
        Guid WorkflowId,
        string CollectionKey,
        IReadOnlyList<WorkflowStatusResponse> Chain,
        FakeTimeProvider Time
    )
    {
        /// <summary>One attempt's events, a snapshot per status, after which the stream ends.</summary>
        public EventStreamWait StreamsSnapshots(params PersistentItemStatus[] headStatuses)
        {
            Client
                .Setup(c => c.StreamCollectionEvents(Namespace, CollectionKey, It.IsAny<CancellationToken>()))
                .Returns(headStatuses.Select(Snapshot).ToAsyncEnumerable());
            return this;
        }

        /// <summary>The engine's snapshot of the collection with its one head at <paramref name="headStatus"/>.</summary>
        public WorkflowCollectionDetailResponse Snapshot(PersistentItemStatus headStatus) =>
            CreateCollection(CollectionKey, WorkflowId, headStatus);

        public void VerifyListed(Times times) =>
            Client.Verify(
                c =>
                    c.ListWorkflows(
                        Namespace,
                        CollectionKey,
                        It.IsAny<Dictionary<string, string>?>(),
                        It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                        It.IsAny<CancellationToken>()
                    ),
                times
            );

        public Task<ProcessNextWorkflowResult> Run(CancellationToken cancellationToken = default) =>
            RunOnFakeClock(Time, () => Service.ResumeAndWaitForWorkflow(Instance, WorkflowId, cancellationToken));
    }

    private static async IAsyncEnumerable<WorkflowCollectionDetailResponse> FaultyStream(
        StreamFault fault,
        string collectionKey,
        Guid workflowId,
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        switch (fault)
        {
            case StreamFault.NotServed:
                throw new HttpRequestException("Not found", null, HttpStatusCode.NotFound);
            case StreamFault.AtCapacity:
                throw new HttpRequestException("Too many requests", null, HttpStatusCode.TooManyRequests);
            case StreamFault.Unreachable:
                throw new HttpRequestException("Connection refused");
            case StreamFault.BreaksMidStream:
                yield return CreateCollection(collectionKey, workflowId, PersistentItemStatus.Processing);
                throw new HttpIOException(HttpRequestError.ResponseEnded);
            case StreamFault.EndsUnsettled:
                yield return CreateCollection(collectionKey, workflowId, PersistentItemStatus.Processing);
                yield break;
            case StreamFault.SilentAfterTheFirstEvent:
                yield return CreateCollection(collectionKey, workflowId, PersistentItemStatus.Processing);
                break;
        }

        await Task.Delay(Timeout.Infinite, cancellationToken);
    }
}
