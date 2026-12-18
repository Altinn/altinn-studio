using System.Text;
using WorkflowEngine.Models;
using WorkflowEngine.TestKit;

// CA1305: StringBuilder interpolation locale — plaintext HTTP output, not locale-sensitive
#pragma warning disable CA1305

namespace WorkflowEngine.Integration.Tests;

public partial class EngineTests
{
    /// <summary>
    /// Documents the full HTTP exchange for a multi-step WebhookCommand workflow.
    /// Captures both inbound (enqueue) and outbound (webhook) requests, serializes
    /// the complete exchange as raw HTTP text to test output for human review.
    /// </summary>
    [Fact]
    public async Task WebhookCommand_FullHttpChatter_DocumentsExchange()
    {
        var output = TestContext.Current.TestOutputHelper!;
        var collectionKey = Guid.NewGuid().ToString();

        // Arrange — 2-step workflow: POST with payload, then GET without payload.
        var step1 = _testHelpers.CreateWebhookStep("/step-1", payload: "step-1-data", contentType: "text/plain");
        var step2 = _testHelpers.CreateWebhookStep("/step-2");
        var request = _testHelpers.CreateEnqueueRequest(
            _testHelpers.CreateWorkflow("chatter-wf", [step1, step2]),
            includeContext: false
        );

        // Use a recording client to capture the actual inbound HTTP exchange
        const string testNamespace = "chatter-test";
        var recorder = new HttpExchangeRecorder();
        using var client = new EngineApiClient(fixture, testNamespace, recorder);

        // Act
        var response = await client.EnqueueWithQueryParams(
            request,
            idempotencyKey: "chatter-idem-key",
            collectionKey: collectionKey
        );
        var workflowId = response.Workflows.Single().DatabaseId;
        var status = await client.WaitForWorkflowStatus(workflowId, PersistentItemStatus.Completed);

        // Capture outbound requests (from WireMock) and inbound exchanges (from recorder)
        var logs = fixture.WireMock.LogEntries;
        var enqueueExchange = recorder.Exchanges.First(e => e.Request.Method == HttpMethod.Post);
        var getExchange = recorder.Exchanges.Last(e =>
            e.Request.Method == HttpMethod.Get
            && e.Request.RequestUri?.PathAndQuery.Contains($"/workflows/{workflowId}", StringComparison.Ordinal) == true
        );

        // --- Serialize as raw HTTP ---

        var http = new StringBuilder();

        // 1. Inbound enqueue request/response (captured from the wire)
        http.AppendLine("###");
        http.AppendLine("### 1. Client → Engine: Enqueue workflow");
        http.AppendLine("###");
        http.AppendLine();
        HttpChatterHelpers.WriteExchange(http, enqueueExchange);

        // 2+3. Outbound webhook requests (captured by WireMock)
        for (int i = 0; i < logs.Count; i++)
        {
            var log = logs[i];
            var callback = log.RequestMessage!;
            var stepNumber = i + 1;

            http.AppendLine();
            http.AppendLine("###");
            http.AppendLine(
                $"### {stepNumber + 1}. Engine → Webhook: Step {stepNumber} ({callback.Method} {callback.AbsolutePath})"
            );
            http.AppendLine("###");
            http.AppendLine();

            HttpChatterHelpers.WriteRequest(http, log);
            HttpChatterHelpers.WriteResponse(http, log);
        }

        // 4. Final workflow status (captured from the wire)
        http.AppendLine();
        http.AppendLine("###");
        http.AppendLine($"### {logs.Count + 2}. Client → Engine: Get completed workflow");
        http.AppendLine("###");
        http.AppendLine();
        HttpChatterHelpers.WriteExchange(http, getExchange);

        var httpText = http.ToString();
        output.WriteLine(HttpChatterHelpers.Scrub(httpText));

        await HttpChatterHelpers.PersistSnapshot(
            httpText,
            "EngineTests.WebhookCommand_FullHttpChatter_DocumentsExchange.http",
            TestContext.Current.CancellationToken
        );

        // --- Assertions ---

        Assert.Equal(PersistentItemStatus.Completed, status.OverallStatus);
        Assert.Equal(2, status.Steps.Count);
        Assert.All(status.Steps, s => Assert.Equal(PersistentItemStatus.Completed, s.Status));
        Assert.Equal(2, logs.Count);

        // Step 1: POST with payload
        var step1Callback = logs[0].RequestMessage!;
        Assert.Equal("POST", step1Callback.Method, ignoreCase: true);
        Assert.Contains("/step-1", step1Callback.AbsolutePath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("step-1-data", step1Callback.Body);

        // Step 2: GET without payload
        var step2Callback = logs[1].RequestMessage!;
        Assert.Equal("GET", step2Callback.Method, ignoreCase: true);
        Assert.Contains("/step-2", step2Callback.AbsolutePath, StringComparison.OrdinalIgnoreCase);

        // Assert metadata headers on each outbound request
        for (int i = 0; i < logs.Count; i++)
        {
            var step = status.Steps[i];

            var headers = logs[i].RequestMessage!.Headers;
            Assert.NotNull(headers);

            var workflowIdHeader = HttpChatterHelpers.GetHeader(headers, WorkflowMetadataConstants.Headers.WorkflowId);
            Assert.Equal(workflowId.ToString(), workflowIdHeader);

            var stepOpIdHeader = HttpChatterHelpers.GetHeader(headers, WorkflowMetadataConstants.Headers.OperationId);
            Assert.Equal(step.OperationId, stepOpIdHeader);

            var idemKeyHeader = HttpChatterHelpers.GetHeader(headers, WorkflowMetadataConstants.Headers.IdempotencyKey);
            Assert.Equal(step.DatabaseId.ToString(), idemKeyHeader);

            Assert.Equal(
                "chatter-test",
                HttpChatterHelpers.GetHeader(headers, WorkflowMetadataConstants.Headers.Namespace)
            );
            Assert.Equal(
                collectionKey,
                HttpChatterHelpers.GetHeader(headers, WorkflowMetadataConstants.Headers.CollectionKey)
            );
        }
    }
}
