using WorkflowEngine.Models;

namespace WorkflowEngine.Core.Tests;

public sealed class InFlightTrackerTests
{
    private static Workflow TrackedWorkflow(PersistentItemStatus status) =>
        new()
        {
            DatabaseId = Guid.NewGuid(),
            OperationId = "tracker-test",
            IdempotencyKey = "tracker-test-key",
            Namespace = "test-ns",
            Steps = [],
            Status = status,
            LeaseToken = Guid.NewGuid(),
        };

    [Fact]
    public void CancelLostLeases_StillProcessingUnderTheSameLease_CancelsAndMarksIt()
    {
        // Arrange
        var tracker = new InFlightTracker(TimeProvider.System);
        var lost = TrackedWorkflow(PersistentItemStatus.Processing);
        var kept = TrackedWorkflow(PersistentItemStatus.Processing);
        using var lostCts = new CancellationTokenSource();
        using var keptCts = new CancellationTokenSource();
        tracker.TryAdd(lost.DatabaseId, lostCts, lost);
        tracker.TryAdd(kept.DatabaseId, keptCts, kept);

        // Act
        var canceled = tracker.CancelLostLeases([(lost.DatabaseId, lost.LeaseToken!.Value)]);

        // Assert
        Assert.Equal(1, canceled);
        Assert.True(lostCts.IsCancellationRequested);
        Assert.True(lost.LeaseLost);
        Assert.False(keptCts.IsCancellationRequested);
        Assert.False(kept.LeaseLost);
        Assert.Null(lost.CancellationRequestedAt);
    }

    [Theory]
    [InlineData(PersistentItemStatus.Completed)]
    [InlineData(PersistentItemStatus.Requeued)]
    [InlineData(PersistentItemStatus.Waiting)]
    [InlineData(PersistentItemStatus.Failed)]
    public void CancelLostLeases_WorkflowAlreadyWrittenOutOfProcessing_LeavesItAlone(PersistentItemStatus status)
    {
        // Arrange: the handler set the new status before the write-back that cleared its own lease
        var tracker = new InFlightTracker(TimeProvider.System);
        var workflow = TrackedWorkflow(status);
        using var cts = new CancellationTokenSource();
        tracker.TryAdd(workflow.DatabaseId, cts, workflow);

        // Act
        var canceled = tracker.CancelLostLeases([(workflow.DatabaseId, workflow.LeaseToken!.Value)]);

        // Assert
        Assert.Equal(0, canceled);
        Assert.False(cts.IsCancellationRequested);
        Assert.False(workflow.LeaseLost);
    }

    [Fact]
    public void CancelLostLeases_TrackedAgainUnderANewLease_LeavesItAlone()
    {
        // Arrange
        var tracker = new InFlightTracker(TimeProvider.System);
        var workflow = TrackedWorkflow(PersistentItemStatus.Processing);
        using var cts = new CancellationTokenSource();
        tracker.TryAdd(workflow.DatabaseId, cts, workflow);

        // Act
        var canceled = tracker.CancelLostLeases([(workflow.DatabaseId, Guid.NewGuid())]);

        // Assert
        Assert.Equal(0, canceled);
        Assert.False(cts.IsCancellationRequested);
    }
}
