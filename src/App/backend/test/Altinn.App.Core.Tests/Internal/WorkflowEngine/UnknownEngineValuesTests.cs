using System.Net;
using System.Text;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine;

public class UnknownEngineValuesTests
{
    [Fact]
    public void LogNew_LogsEachValueOnce_HoweverOftenItIsRead()
    {
        var values = new UnknownEngineValues();
        var logger = new FakeLogger();

        values.Record(nameof(PersistentItemStatus), "Suspended");
        values.Record(nameof(PersistentItemStatus), "Suspended");
        values.LogNew(logger);
        values.Record(nameof(PersistentItemStatus), "Suspended");
        values.Record(nameof(WorkflowRole), "Suspended");
        values.LogNew(logger);

        Assert.Equal(
            ["PersistentItemStatus.Suspended", "WorkflowRole.Suspended"],
            logger.Collector.GetSnapshot().Select(record => record.StructuredState?[0].Value)
        );
        Assert.All(logger.Collector.GetSnapshot(), record => Assert.Equal(LogLevel.Warning, record.Level));
    }

    [Fact]
    public void Record_KeepsABoundedNumberOfValues_EvenWhenRecordedConcurrently()
    {
        var values = new UnknownEngineValues();
        var logger = new FakeLogger();

        Parallel.For(0, 1000, i => values.Record(nameof(PersistentItemStatus), $"Status{i}"));
        values.LogNew(logger);

        Assert.Equal(100, logger.Collector.Count);
    }

    [Fact]
    public void Record_ValueThatIsNotAPlainName_IsLoggedWithoutItsText()
    {
        var values = new UnknownEngineValues();
        var logger = new FakeLogger();

        values.Record(nameof(PersistentItemStatus), "Forged\nline");
        values.Record(nameof(PersistentItemStatus), "Completed, Failed");
        values.Record(nameof(PersistentItemStatus), new string('x', 65));
        values.Record(nameof(PersistentItemStatus), "");
        values.LogNew(logger);

        Assert.Equal(
            "a PersistentItemStatus that is not a plain name",
            Assert.Single(logger.Collector.GetSnapshot()).StructuredState?[0].Value
        );
    }

    [Theory]
    [InlineData("Suspended")]
    [InlineData("42")]
    [InlineData("-1")]
    [InlineData("1.5")]
    public void Record_NameOrNumber_IsLoggedAsItCame(string value)
    {
        var values = new UnknownEngineValues();
        var logger = new FakeLogger();

        values.Record(nameof(PersistentItemStatus), value);
        values.LogNew(logger);

        Assert.Equal(
            $"PersistentItemStatus.{value}",
            Assert.Single(logger.Collector.GetSnapshot()).StructuredState?[0].Value
        );
    }
}

/// <summary>
/// Reads through the process-wide <see cref="UnknownEngineValues.Shared"/>, which any test that reads the engine also
/// drains. The collection keeps those tests from running at the same time.
/// </summary>
[Collection(nameof(UnknownEngineValuesSharedCollection))]
public class UnknownEngineValuesSharedTests
{
    private const string Namespace = "ttd/app";

    [Fact]
    public async Task StatusRead_WithAValueThisVersionDoesNotKnow_LogsAWarningNamingItOnce()
    {
        string unknownStatus = $"Suspended{Guid.NewGuid():N}";
        var logger = new FakeLogger<WorkflowEngineClient>();
        WorkflowEngineClient client = CreateClient(
            $$"""
            {
              "key": "collection",
              "namespace": "{{Namespace}}",
              "createdAt": "2026-11-11T10:00:00+00:00",
              "heads": [{ "databaseId": "{{Guid.NewGuid()}}", "status": "{{unknownStatus}}" }]
            }
            """,
            "application/json",
            logger
        );

        await client.GetCollection(Namespace, "collection");
        await client.GetCollection(Namespace, "collection");

        AssertOneWarningNaming(unknownStatus, logger);
    }

    [Fact]
    public async Task CollectionEvent_WithAValueThisVersionDoesNotKnow_LogsAWarningNamingIt()
    {
        string unknownStatus = $"Suspended{Guid.NewGuid():N}";
        var logger = new FakeLogger<WorkflowEngineClient>();
        WorkflowEngineClient client = CreateClient(
            $$"""
            data: {"key":"collection","namespace":"{{Namespace}}","createdAt":"2026-11-11T10:00:00+00:00","heads":[{"databaseId":"{{Guid.NewGuid()}}","status":"{{unknownStatus}}"}]}


            """,
            "text/event-stream",
            logger
        );

        await foreach (WorkflowCollectionDetailResponse _ in client.StreamCollectionEvents(Namespace, "collection")) { }

        AssertOneWarningNaming(unknownStatus, logger);
    }

    [Fact]
    public async Task MailboxClose_WithAReasonThisVersionDoesNotKnow_LogsAWarningNamingIt()
    {
        // A mailbox exchange can end with no status read after it, so the close logs what it read itself.
        string unknownReason = $"Superseded{Guid.NewGuid():N}";
        var logger = new FakeLogger<WorkflowEngineClient>();
        WorkflowEngineClient client = CreateClient(
            $$"""
            {
              "id": "{{Guid.NewGuid()}}",
              "namespace": "{{Namespace}}",
              "idempotencyKey": "key",
              "timeout": "01:00:00",
              "deadline": "2026-11-11T11:00:00+00:00",
              "status": "Disposed",
              "disposedReason": "{{unknownReason}}",
              "nextIdx": 0,
              "nextSeq": 0,
              "createdAt": "2026-11-11T10:00:00+00:00"
            }
            """,
            "application/json",
            logger
        );

        await client.CloseMailbox(Namespace, Guid.NewGuid());

        AssertOneWarningNaming(unknownReason, logger);
    }

    private static WorkflowEngineClient CreateClient(
        string body,
        string mediaType,
        ILogger<WorkflowEngineClient> logger
    ) =>
        new(
            new HttpClient(new FixedResponseHandler(body, mediaType)),
            Options.Create(new PlatformSettings { ApiWorkflowEngineEndpoint = "http://workflow-engine/api/v1/" }),
            logger
        );

    private static void AssertOneWarningNaming(string value, FakeLogger logger)
    {
        FakeLogRecord warning = Assert.Single(
            logger.Collector.GetSnapshot(),
            record => record.Message.Contains(value, StringComparison.Ordinal)
        );
        Assert.Equal(LogLevel.Warning, warning.Level);
    }

    private sealed class FixedResponseHandler(string body, string mediaType) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) =>
            Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, mediaType),
                }
            );
    }
}

[CollectionDefinition(nameof(UnknownEngineValuesSharedCollection), DisableParallelization = true)]
public class UnknownEngineValuesSharedCollection;
