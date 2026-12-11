using WorkflowEngine.Data.Entities;
using WorkflowEngine.Data.Extensions;
using WorkflowEngine.Models;

namespace WorkflowEngine.Data.Tests.Entities;

public class WorkflowEntityTests
{
    private static WorkflowEntity CreateWorkflowEntity(params StepEntity[] steps) =>
        new()
        {
            Id = Guid.Parse("11111111-2222-3333-4444-555555555555"),
            CollectionKey = "test-collection-key",
            IdempotencyKey = "wf-key",
            Namespace = "test-tenant",
            OperationId = "next",
            CreatedAt = new DateTimeOffset(2025, 6, 15, 10, 30, 0, TimeSpan.Zero),
            StartAt = new DateTimeOffset(2025, 6, 15, 12, 0, 0, TimeSpan.Zero),
            UpdatedAt = new DateTimeOffset(2025, 6, 15, 10, 35, 0, TimeSpan.Zero),
            BackoffUntil = new DateTimeOffset(2025, 6, 15, 12, 31, 0, TimeSpan.Zero),
            ThrottledUntil = new DateTimeOffset(2025, 6, 15, 12, 45, 0, TimeSpan.Zero),
            Status = PersistentItemStatus.Processing,
            Labels = new Dictionary<string, string> { ["env"] = "test" },
            ContextJson = """{"key":"value"}""",
            DistributedTraceContext = "trace-ctx-abc",
            Steps = steps.ToList(),
        };

    private static StepEntity CreateStepEntity(int order = 0) =>
        new()
        {
            Id = Guid.NewGuid(),
            OperationId = "noop",
            Status = PersistentItemStatus.Enqueued,
            ProcessingOrder = order,
            CreatedAt = new DateTimeOffset(2025, 6, 15, 10, 30, 0, TimeSpan.Zero),
            CommandJson = """{"type":"app"}""",
        };

    [Fact]
    public void ToDomainModel_FromDomainModel_RoundTrip_PreservesAllFields()
    {
        // Arrange
        var entity = CreateWorkflowEntity(CreateStepEntity(0), CreateStepEntity(1));

        // Act
        var domain = entity.ToDomainModel();
        var roundTripped = WorkflowEntity.FromDomainModel(domain);

        // Assert
        Assert.Equal(entity.Id, roundTripped.Id);
        Assert.Equal(entity.CollectionKey, roundTripped.CollectionKey);
        Assert.Equal(entity.Namespace, roundTripped.Namespace);
        Assert.Equal(entity.OperationId, roundTripped.OperationId);
        Assert.Equal(entity.CreatedAt, roundTripped.CreatedAt);
        Assert.Equal(entity.StartAt, roundTripped.StartAt);
        Assert.Equal(entity.UpdatedAt, roundTripped.UpdatedAt);
        Assert.Equal(entity.BackoffUntil, roundTripped.BackoffUntil);
        Assert.Equal(entity.ThrottledUntil, roundTripped.ThrottledUntil);
        Assert.Equal(entity.Status, roundTripped.Status);
        Assert.Equal(entity.DistributedTraceContext, roundTripped.DistributedTraceContext);
        Assert.Equal(entity.Steps.Count, roundTripped.Steps.Count);
    }

    [Fact]
    public void FromDomainModel_DeadlineWithAnOffset_IsStoredAsTheSameInstantInUtc()
    {
        var deadline = new DateTimeOffset(2026, 6, 15, 12, 30, 0, TimeSpan.FromHours(2));
        var request = new WorkflowRequest
        {
            OperationId = "next",
            Steps =
            [
                new StepRequest
                {
                    OperationId = "notify",
                    Command = CommandDefinition.Create("webhook", new { uri = "https://example.com/hook" }),
                },
            ],
            Deadline = deadline,
        };
        var metadata = new WorkflowRequestMetadata("test-tenant", "wf-key", null, deadline.AddMinutes(-1), null);
        var enqueue = new WorkflowEnqueueRequest { Workflows = [request] };

        var entity = WorkflowEntity.FromDomainModel(request.ToWorkflow(metadata, enqueue));

        Assert.Equal(deadline, entity.Deadline);
        Assert.Equal(TimeSpan.Zero, entity.Deadline?.Offset);
    }

    [Fact]
    public void ToDomainModel_MapsNamespaceAndLabelsCorrectly()
    {
        // Arrange
        var entity = CreateWorkflowEntity();

        // Act
        var domain = entity.ToDomainModel();

        // Assert
        Assert.Equal("test-tenant", domain.Namespace);
        Assert.Equal("test-collection-key", domain.CollectionKey);
        Assert.NotNull(domain.Labels);
        Assert.Equal("test", domain.Labels["env"]);
        Assert.NotNull(domain.Context);
    }

    [Fact]
    public void Steps_AreOrdered_ByProcessingOrder()
    {
        // Arrange — steps added in reverse order
        var entity = CreateWorkflowEntity(CreateStepEntity(2), CreateStepEntity(0), CreateStepEntity(1));

        // Act
        var domain = entity.ToDomainModel();

        // Assert
        Assert.Equal(0, domain.Steps[0].ProcessingOrder);
        Assert.Equal(1, domain.Steps[1].ProcessingOrder);
        Assert.Equal(2, domain.Steps[2].ProcessingOrder);
    }
}
