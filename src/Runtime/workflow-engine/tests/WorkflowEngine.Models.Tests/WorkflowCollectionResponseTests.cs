using System.Text.Json;

namespace WorkflowEngine.Models.Tests;

public class WorkflowCollectionResponseTests
{
    private static readonly JsonSerializerOptions _options = new();

    private static WorkflowCollectionResponse CreateResponse(CollectionWorkflowCounts? counts) =>
        new()
        {
            Key = "col-1",
            Namespace = "ttd:app",
            Heads = [Guid.NewGuid()],
            CreatedAt = DateTimeOffset.UtcNow,
            WorkflowCounts = counts,
        };

    [Fact]
    public void WorkflowCounts_WhenNull_IsOmittedFromWire()
    {
        // The rollup is nullable-optional for wire additivity: an older engine simply omits it,
        // and consumers must tolerate absence.
        var json = JsonSerializer.Serialize(CreateResponse(counts: null), _options);

        Assert.DoesNotContain("workflowCounts", json, StringComparison.Ordinal);
    }

    [Fact]
    public void WorkflowCounts_WhenPopulated_CarriesTotalAndBothRoles()
    {
        var counts = new CollectionWorkflowCounts
        {
            Total = 12,
            Primary = new WorkflowRoleCounts
            {
                Active = 3,
                Failed = 0,
                Requeued = 1,
                Waiting = 2,
                Held = 0,
            },
            Auxiliary = new WorkflowRoleCounts
            {
                Active = 4,
                Failed = 1,
                Requeued = 0,
                Waiting = 0,
                Held = 3,
            },
        };

        var json = JsonSerializer.Serialize(CreateResponse(counts), _options);

        using var doc = JsonDocument.Parse(json);
        var element = doc.RootElement.GetProperty("workflowCounts");
        Assert.Equal(12, element.GetProperty("total").GetInt32());

        var primary = element.GetProperty("primary");
        Assert.Equal(3, primary.GetProperty("active").GetInt32());
        Assert.Equal(0, primary.GetProperty("failed").GetInt32());
        Assert.Equal(1, primary.GetProperty("requeued").GetInt32());
        Assert.Equal(2, primary.GetProperty("waiting").GetInt32());
        Assert.Equal(0, primary.GetProperty("held").GetInt32());

        var auxiliary = element.GetProperty("auxiliary");
        Assert.Equal(4, auxiliary.GetProperty("active").GetInt32());
        Assert.Equal(1, auxiliary.GetProperty("failed").GetInt32());
        Assert.Equal(0, auxiliary.GetProperty("requeued").GetInt32());
        Assert.Equal(0, auxiliary.GetProperty("waiting").GetInt32());
        Assert.Equal(3, auxiliary.GetProperty("held").GetInt32());
    }

    [Fact]
    public void LatestFailure_IsOmittedWhenNull_AndLeavesOutWhatTheErrorDidNotCarry()
    {
        var healthy = JsonSerializer.Serialize(CreateResponse(counts: null), _options);
        var failing = JsonSerializer.Serialize(
            CreateResponse(counts: null) with
            {
                LatestFailure = new CollectionLatestFailure
                {
                    WorkflowId = Guid.NewGuid(),
                    FailedAt = DateTimeOffset.UtcNow,
                    StepOperationId = "SavePdf",
                    StepLabels = new Dictionary<string, string>(),
                    HttpStatusCode = 503,
                },
            },
            _options
        );

        Assert.DoesNotContain("latestFailure", healthy, StringComparison.Ordinal);
        var failure = JsonDocument.Parse(failing).RootElement.GetProperty("latestFailure");
        Assert.Equal("SavePdf", failure.GetProperty("stepOperationId").GetString());
        Assert.Equal(503, failure.GetProperty("httpStatusCode").GetInt32());
        Assert.Equal(JsonValueKind.Object, failure.GetProperty("stepLabels").ValueKind);
        Assert.False(failure.TryGetProperty("errorType", out _));
        Assert.False(failure.TryGetProperty("message", out _));
    }

    [Fact]
    public void ListResponse_UnmatchedKeys_IsOmittedWhenNullAndExplicitWhenEmpty()
    {
        // unmatchedKeys is an annotate-mode concept: absent (null) outside annotate mode, but an
        // explicit empty array when every requested key matched.
        var baseResponse = new WorkflowCollectionListResponse
        {
            Data = [],
            PageSize = 25,
            TotalCount = 0,
        };

        var listModeJson = JsonSerializer.Serialize(baseResponse, _options);
        Assert.DoesNotContain("unmatchedKeys", listModeJson, StringComparison.Ordinal);

        var annotateJson = JsonSerializer.Serialize(baseResponse with { UnmatchedKeys = [] }, _options);
        using var doc = JsonDocument.Parse(annotateJson);
        Assert.Equal(0, doc.RootElement.GetProperty("unmatchedKeys").GetArrayLength());
    }
}
