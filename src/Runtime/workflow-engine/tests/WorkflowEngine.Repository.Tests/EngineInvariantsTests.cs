using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using WorkflowEngine.Data;
using WorkflowEngine.Data.Repository;
using WorkflowEngine.Models;
using WorkflowEngine.Repository.Tests.Fixtures;
using WorkflowEngine.TestKit;

namespace WorkflowEngine.Repository.Tests;

/// <summary>
/// Proves that each invariant check can fail. A check that never fires passes every test whether the engine keeps the
/// invariant or not, so each case breaks one invariant in a state that otherwise holds them all, and expects exactly
/// that one to be reported.
/// </summary>
[Collection(PostgresCollection.Name)]
[BreaksEngineInvariants("Writes each violation on purpose.")]
public sealed class EngineInvariantsTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string Ns = "invariants-ns";

    public async ValueTask InitializeAsync() => await fixture.Reset();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task FindViolations_StateTheEngineWrote_FindsNone()
    {
        // Arrange
        await BuildScene();

        // Act
        var violations = await EngineInvariants.FindViolations(
            fixture.ConnectionString,
            TestContext.Current.CancellationToken
        );

        // Assert
        Assert.Empty(violations);
    }

    [Theory]
    [InlineData(EngineInvariants.LeaseIffProcessing)]
    [InlineData(EngineInvariants.HeartbeatIffProcessing)]
    [InlineData(EngineInvariants.CompletedWorkflowCompletedSteps)]
    [InlineData(EngineInvariants.CompletedAfterDependencies)]
    [InlineData(EngineInvariants.StepsCompleteInOrder)]
    [InlineData(EngineInvariants.StepNeverHeld)]
    [InlineData(EngineInvariants.DeliveriesGapless)]
    [InlineData(EngineInvariants.ReceiversGapless)]
    [InlineData(EngineInvariants.DeadlineFixedAtMint)]
    [InlineData(EngineInvariants.ClaimedAfterRelease)]
    [InlineData(EngineInvariants.ReceiverRegistered)]
    [InlineData(EngineInvariants.HeldReceiverParked)]
    [InlineData(EngineInvariants.WakeNotLost)]
    [InlineData(EngineInvariants.ClosureReleasesParked)]
    [InlineData(EngineInvariants.ReleasedMeaningFrozen)]
    [InlineData(EngineInvariants.RunnableReceiverReleased)]
    public async Task FindViolations_OneInvariantBroken_ReportsOnlyThatInvariant(string invariant)
    {
        // Arrange
        var scene = await BuildScene();
        await using var context = fixture.CreateDbContext();
        await context.Database.ExecuteSqlAsync(Break(invariant, scene), TestContext.Current.CancellationToken);

        // Act
        var violations = await EngineInvariants.FindViolations(
            fixture.ConnectionString,
            TestContext.Current.CancellationToken
        );

        // Assert
        Assert.NotEmpty(violations);
        Assert.All(violations, v => Assert.Equal(invariant, v.Invariant));
    }

    [Fact]
    public void EveryInvariant_HasACaseThatBreaksIt()
    {
        var declared = typeof(EngineInvariants)
            .GetFields()
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToHashSet();

        var covered = typeof(EngineInvariantsTests)
            .GetMethod(nameof(FindViolations_OneInvariantBroken_ReportsOnlyThatInvariant))!
            .GetCustomAttributes(typeof(InlineDataAttribute), false)
            .Cast<InlineDataAttribute>()
            .Select(a => (string)a.Data[0]!)
            .ToHashSet();

        Assert.Equal(declared.Order(), covered.Order());
    }

    /// <summary>
    /// One update that breaks <paramref name="invariant"/> and no other.
    /// </summary>
    private static FormattableString Break(string invariant, Scene s) =>
        invariant switch
        {
            EngineInvariants.LeaseIffProcessing =>
                $"UPDATE engine.workflows SET lease_token = gen_random_uuid() WHERE id = {s.Dependency}",
            EngineInvariants.HeartbeatIffProcessing =>
                $"UPDATE engine.workflows SET heartbeat_at = now() WHERE id = {s.Dependency}",
            EngineInvariants.CompletedWorkflowCompletedSteps =>
                $"UPDATE engine.steps SET status = {(int)PersistentItemStatus.Failed} WHERE job_id = {s.Dependency} AND processing_order = (SELECT max(processing_order) FROM engine.steps WHERE job_id = {s.Dependency})",
            EngineInvariants.CompletedAfterDependencies =>
                $"UPDATE engine.workflows SET status = {(int)PersistentItemStatus.Failed} WHERE id = {s.Dependency}",
            EngineInvariants.StepsCompleteInOrder =>
                $"UPDATE engine.steps SET status = {(int)PersistentItemStatus.Completed} WHERE job_id = {s.Pending} AND processing_order = (SELECT max(processing_order) FROM engine.steps WHERE job_id = {s.Pending})",
            EngineInvariants.StepNeverHeld =>
                $"UPDATE engine.steps SET status = {(int)PersistentItemStatus.Held} WHERE job_id = {s.Pending}",
            EngineInvariants.DeliveriesGapless =>
                $"UPDATE engine.mailboxes SET next_idx = next_idx + 1 WHERE id = {s.Mailbox}",
            EngineInvariants.ReceiversGapless =>
                $"UPDATE engine.mailboxes SET next_seq = next_seq + 1 WHERE id = {s.Mailbox}",
            EngineInvariants.DeadlineFixedAtMint =>
                $"UPDATE engine.mailboxes SET deadline = deadline + interval '1 hour' WHERE id = {s.Mailbox}",
            EngineInvariants.ClaimedAfterRelease =>
                $"UPDATE engine.mailbox_receivers SET claimed_at = now() WHERE workflow_id = {s.HeldReceiver}",
            EngineInvariants.ReceiverRegistered =>
                $"UPDATE engine.workflows SET mailbox_id = {s.OtherMailbox} WHERE id = {s.RunnableReceiver}",
            EngineInvariants.HeldReceiverParked =>
                $"UPDATE engine.workflows SET mailbox_id = NULL WHERE id = {s.HeldReceiver}",
            EngineInvariants.WakeNotLost => $"""
                INSERT INTO engine.mailbox_deliveries (mailbox_id, idx, idempotency_key, payload, accepted_at)
                VALUES ({s.Mailbox}, 1, 'unwoken', {"{}"}, now());
                UPDATE engine.mailboxes SET next_idx = 2 WHERE id = {s.Mailbox}
                """,
            EngineInvariants.ClosureReleasesParked =>
                $"UPDATE engine.mailboxes SET status = 'disposed', disposed_reason = 'request', disposed_at = now() WHERE id = {s.Mailbox}",
            EngineInvariants.ReleasedMeaningFrozen => $"""
                UPDATE engine.mailbox_receivers SET released_at = now() WHERE workflow_id = {s.HeldReceiver};
                UPDATE engine.workflows SET status = {(int)PersistentItemStatus.Enqueued} WHERE id = {s.HeldReceiver}
                """,
            EngineInvariants.RunnableReceiverReleased =>
                $"UPDATE engine.workflows SET status = {(int)PersistentItemStatus.Enqueued} WHERE id = {s.HeldReceiver}",
            _ => throw new ArgumentOutOfRangeException(nameof(invariant), invariant, "No case breaks this invariant."),
        };

    /// <summary>The rows <see cref="BuildScene"/> wrote.</summary>
    private sealed record Scene(
        Guid Dependency,
        Guid Dependent,
        Guid Pending,
        Guid Mailbox,
        Guid OtherMailbox,
        Guid RunnableReceiver,
        Guid HeldReceiver
    );

    /// <summary>
    /// A state that holds every invariant and gives each one rows to break: a completed workflow with two steps and a
    /// completed dependent, a pending workflow with two steps, and an open mailbox with a delivered message, a
    /// receiver created runnable at its position, and a receiver parked at the next one.
    /// </summary>
    private async Task<Scene> BuildScene()
    {
        var repository = fixture.CreateRepository();

        var dependency = await Enqueue(repository, TwoSteps("dependency"), "dependency");
        var dependent = await Enqueue(repository, TwoSteps("dependent") with { DependsOn = [dependency] }, "dependent");
        var pending = await Enqueue(repository, TwoSteps("pending"), "pending");

        await using (var context = fixture.CreateDbContext())
        {
            var completed = (int)PersistentItemStatus.Completed;
            await context.Database.ExecuteSqlAsync(
                $"""
                UPDATE engine.workflows SET status = {completed} WHERE id IN ({dependency}, {dependent});
                UPDATE engine.steps SET status = {completed} WHERE job_id IN ({dependency}, {dependent})
                """,
                TestContext.Current.CancellationToken
            );
        }

        var mailbox = await MintMailbox(repository, "mailbox");
        var otherMailbox = await MintMailbox(repository, "other-mailbox");
        Assert.IsType<MailboxDeliveryResult.Accepted>(
            await repository.DeliverToMailbox(
                mailbox,
                Ns,
                "message-0",
                payload: "{}",
                DateTimeOffset.UtcNow,
                maxLogLength: 100,
                TestContext.Current.CancellationToken
            )
        );
        var runnableReceiver = await Enqueue(repository, Receiver(mailbox), "runnable-receiver");
        var heldReceiver = await Enqueue(repository, Receiver(mailbox), "held-receiver");

        return new Scene(dependency, dependent, pending, mailbox, otherMailbox, runnableReceiver, heldReceiver);
    }

    private static WorkflowRequest TwoSteps(string operationId) =>
        new()
        {
            OperationId = operationId,
            Steps =
            [
                new StepRequest
                {
                    OperationId = "first",
                    Command = new CommandDefinition { Type = "app" },
                },
                new StepRequest
                {
                    OperationId = "second",
                    Command = new CommandDefinition { Type = "app" },
                },
            ],
        };

    private static WorkflowRequest Receiver(Guid mailboxId) =>
        new()
        {
            OperationId = "receive",
            Mailbox = new MailboxReference { Id = mailboxId },
            Steps =
            [
                new StepRequest
                {
                    OperationId = "handle-reply",
                    Command = new CommandDefinition { Type = "app" },
                },
            ],
        };

    private static async Task<Guid> MintMailbox(EngineRepository repository, string key) =>
        Assert
            .IsType<MailboxMintResult.Minted>(
                await repository.MintMailbox(
                    Guid.CreateVersion7(),
                    Ns,
                    key,
                    collectionKey: null,
                    TimeSpan.FromHours(1),
                    DateTimeOffset.UtcNow,
                    maxOpenPerCollection: 100,
                    TestContext.Current.CancellationToken
                )
            )
            .Mailbox.Id;

    private static async Task<Guid> Enqueue(EngineRepository repository, WorkflowRequest workflow, string key)
    {
        var metadata = new WorkflowRequestMetadata(Ns, key, null, DateTimeOffset.UtcNow, null);
        var results = await repository.BatchEnqueueWorkflows(
            [
                new BufferedEnqueueRequest(
                    new WorkflowEnqueueRequest { Workflows = [workflow] },
                    metadata,
                    SHA256.HashData(Encoding.UTF8.GetBytes(key)),
                    new TaskCompletionSource<WorkflowEnqueueOutcome>(TaskCreationOptions.RunContinuationsAsynchronously)
                ),
            ],
            TestContext.Current.CancellationToken
        );
        var ids = Assert.Single(results).WorkflowIds;
        Assert.NotNull(ids);
        return Assert.Single(ids);
    }
}
