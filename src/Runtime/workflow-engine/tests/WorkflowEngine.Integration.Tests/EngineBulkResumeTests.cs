using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.PostgreSql;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WorkflowEngine.Commands.Webhook;
using WorkflowEngine.Data.Context;
using WorkflowEngine.Data.Services;
using WorkflowEngine.Models;
using WorkflowEngine.TestKit;

namespace WorkflowEngine.Integration.Tests;

/// <summary>
/// Integration tests for the failure group list and the bulk resume that acts on one group. Each test creates its
/// own <see cref="EngineWebApplicationFactory{TProgram}"/>, as the single-resume tests do.
/// </summary>
public sealed class EngineBulkResumeTests : IAsyncLifetime, IEngineDatabaseFixture
{
    private const string TestNamespace = "ttd:bulk-resume-tests";
    private const string Broken = "/broken";
    private const string AlsoBroken = "/also-broken";

    private static string WorkflowsPath => $"/api/v1/{Uri.EscapeDataString(TestNamespace)}/workflows";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18").Build();

    public string EngineConnectionString => _postgres.GetConnectionString();
    private WireMockServer _wireMock = null!;

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();
        await new DbMigrationService(NullLogger<DbMigrationService>.Instance).Migrate(_postgres.GetConnectionString());
        _wireMock = WireMockServer.Start();
    }

    public async ValueTask DisposeAsync()
    {
        _wireMock.Stop();
        _wireMock.Dispose();
        await _postgres.DisposeAsync();
    }

    [Fact]
    public async Task Failures_NothingFailed_Returns204()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"{WorkflowsPath}/failures", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Resume_OneFailureGroup_ATestBatchThenTheRest_LeavesTheOtherGroupFailed()
    {
        FailPaths(Broken, AlsoBroken);
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        Guid[] broken =
        [
            await EnqueueWorkflow(client, Broken),
            await EnqueueWorkflow(client, Broken),
            await EnqueueWorkflow(client, Broken),
        ];
        var alsoBroken = await EnqueueWorkflow(client, AlsoBroken);
        foreach (var workflowId in broken.Append(alsoBroken))
            await WaitForStatus(workflowId, PersistentItemStatus.Failed);

        var failures = await client.GetFromJsonAsync<WorkflowFailureGroupListResponse>(
            $"{WorkflowsPath}/failures",
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(failures);
        Assert.Equal(2, failures.Groups.Count);
        var group = failures.Groups[0];
        Assert.Equal(Broken, group.StepOperationId);
        Assert.Equal(500, group.HttpStatusCode);
        Assert.Null(group.ErrorType);
        Assert.Equal(3, group.Count);
        Assert.Contains(group.SampleWorkflowId, broken);
        Assert.Contains("500", group.SampleMessage, StringComparison.Ordinal);

        FailPaths(AlsoBroken);
        var request = new ResumeFailedWorkflowsRequest
        {
            StepOperationId = group.StepOperationId,
            StepLabels = new Dictionary<string, string>(group.StepLabels),
            HttpStatusCode = group.HttpStatusCode,
            ErrorType = group.ErrorType,
            FailedBefore = failures.EvaluatedAt,
            Limit = 1,
        };

        var testBatch = await Resume(client, request, HttpStatusCode.Accepted);
        var testWorkflow = Assert.Single(testBatch.Resumed);
        Assert.Contains(testWorkflow, broken);
        Assert.Equal(2, testBatch.Remaining);
        await WaitForStatus(testWorkflow, PersistentItemStatus.Completed);

        var rest = await Resume(client, request with { Limit = 10 }, HttpStatusCode.Accepted);
        Assert.Equal(broken.Except([testWorkflow]).Order(), rest.Resumed.Order());
        Assert.Equal(0, rest.Remaining);
        foreach (var workflowId in rest.Resumed)
            await WaitForStatus(workflowId, PersistentItemStatus.Completed);

        var nothingLeft = await Resume(client, request with { Limit = 10 }, HttpStatusCode.OK);
        Assert.Empty(nothingLeft.Resumed);
        Assert.Null(nothingLeft.LastReleaseAt);
        await WaitForStatus(alsoBroken, PersistentItemStatus.Failed);
    }

    [Fact]
    public async Task Resume_OneMessageVariant_LeavesTheGroupsOtherVariantFailed()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        FailPath(Broken, () => $"Archive is down, instance {Guid.NewGuid()}");
        Guid[] archiveDown = [await EnqueueWorkflow(client, Broken), await EnqueueWorkflow(client, Broken)];
        foreach (var workflowId in archiveDown)
            await WaitForStatus(workflowId, PersistentItemStatus.Failed);

        FailPath(Broken, () => "Signee list is empty");
        var emptyList = await EnqueueWorkflow(client, Broken);
        await WaitForStatus(emptyList, PersistentItemStatus.Failed);

        var failures = await client.GetFromJsonAsync<WorkflowFailureGroupListResponse>(
            $"{WorkflowsPath}/failures",
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(failures);
        var group = Assert.Single(failures.Groups);
        Assert.Equal(3, group.Count);
        Assert.Equal(2, group.MessageVariantCount);
        var variant = group.MessageVariants[0];
        Assert.Equal(2, variant.Count);
        Assert.Equal(
            "Webhook execution failed with status 500: Archive is down, instance *",
            variant.NormalizedMessage
        );
        Assert.Contains(variant.SampleWorkflowId, archiveDown);
        Assert.Equal(1, group.MessageVariants[1].Count);

        FailPaths();
        var resumed = await Resume(
            client,
            new ResumeFailedWorkflowsRequest
            {
                StepOperationId = group.StepOperationId,
                StepLabels = new Dictionary<string, string>(group.StepLabels),
                HttpStatusCode = group.HttpStatusCode,
                ErrorType = group.ErrorType,
                NormalizedMessage = variant.NormalizedMessage,
                FailedBefore = failures.EvaluatedAt,
                Limit = 10,
            },
            HttpStatusCode.Accepted
        );

        Assert.Equal(archiveDown.Order(), resumed.Resumed.Order());
        Assert.Equal(0, resumed.Remaining);
        foreach (var workflowId in archiveDown)
            await WaitForStatus(workflowId, PersistentItemStatus.Completed);
        await WaitForStatus(emptyList, PersistentItemStatus.Failed);
    }

    [Fact]
    public async Task Resume_NormalizedMessageLongerThanTheEngineKeeps_Returns400()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var request = new ResumeFailedWorkflowsRequest
        {
            StepOperationId = Broken,
            NormalizedMessage = new string('x', ResumeFailedWorkflowsRequest.MaxNormalizedMessageLength + 1),
            FailedBefore = DateTimeOffset.UtcNow.AddMinutes(-1),
            Limit = 1,
        };

        using var response = await client.PostAsJsonAsync(
            $"{WorkflowsPath}/resume",
            request,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken);
        Assert.Contains("normalizedMessage", problem?.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resume_Paced_HoldsTheSecondWorkflowBackAndContinuesThePaceAcrossRequests()
    {
        FailPaths(Broken);
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        Guid[] broken =
        [
            await EnqueueWorkflow(client, Broken),
            await EnqueueWorkflow(client, Broken),
            await EnqueueWorkflow(client, Broken),
        ];
        foreach (var workflowId in broken)
            await WaitForStatus(workflowId, PersistentItemStatus.Failed);

        FailPaths();
        var request = new ResumeFailedWorkflowsRequest
        {
            StepOperationId = Broken,
            HttpStatusCode = 500,
            FailedBefore = DateTimeOffset.UtcNow,
            Limit = 2,
            PerMinute = 2,
        };

        var first = await Resume(client, request, HttpStatusCode.Accepted);
        var second = await Resume(client, request with { ReleaseAfter = first.LastReleaseAt }, HttpStatusCode.Accepted);

        Assert.Equal(2, first.Resumed.Count);
        Assert.Equal(first.ResumedAt.AddSeconds(30), first.LastReleaseAt);
        Assert.Equal(first.ResumedAt.AddSeconds(60), second.LastReleaseAt);
        Assert.Equal(0, second.Remaining);

        await WaitForStatus(first.Resumed[0], PersistentItemStatus.Completed);
        await using var context = CreateDbContext();
        var held = await context
            .Workflows.AsNoTracking()
            .Where(w => w.Id == first.Resumed[1] || w.Id == second.Resumed[0])
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.All(held, workflow => Assert.Equal(PersistentItemStatus.Enqueued, workflow.Status));
    }

    [Fact]
    public async Task Resume_InstantsGivenWithAnOffset_AreReadAsTheSameInstants()
    {
        FailPaths(Broken);
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        Guid[] broken = [await EnqueueWorkflow(client, Broken), await EnqueueWorkflow(client, Broken)];
        foreach (var workflowId in broken)
            await WaitForStatus(workflowId, PersistentItemStatus.Failed);

        FailPaths();
        var oslo = TimeSpan.FromHours(1);
        var request = new ResumeFailedWorkflowsRequest
        {
            StepOperationId = Broken,
            HttpStatusCode = 500,
            FailedFrom = DateTimeOffset.UtcNow.AddHours(-1).ToOffset(oslo),
            FailedBefore = DateTimeOffset.UtcNow.ToOffset(oslo),
            Limit = 1,
            PerMinute = 2,
        };

        var first = await Resume(client, request, HttpStatusCode.Accepted);
        var second = await Resume(
            client,
            request with
            {
                ReleaseAfter = first.LastReleaseAt?.ToOffset(oslo),
            },
            HttpStatusCode.Accepted
        );

        Assert.Single(first.Resumed);
        Assert.Single(second.Resumed);
        Assert.Equal(first.ResumedAt.AddSeconds(30), second.LastReleaseAt);
        Assert.Equal(0, second.Remaining);
    }

    [Fact]
    public async Task Failures_BoundGivenWithAnOffset_CountsUpToThatInstant()
    {
        FailPaths(Broken);
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await WaitForStatus(await EnqueueWorkflow(client, Broken), PersistentItemStatus.Failed);
        var before = DateTimeOffset.UtcNow.AddHours(-1).ToOffset(TimeSpan.FromHours(1));

        using var earlier = await client.GetAsync(
            $"{WorkflowsPath}/failures?failedBefore={Uri.EscapeDataString(before.ToString("O"))}",
            TestContext.Current.CancellationToken
        );
        var now = await client.GetFromJsonAsync<WorkflowFailureGroupListResponse>(
            $"{WorkflowsPath}/failures?failedBefore={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(1).ToString("O"))}",
            TestContext.Current.CancellationToken
        );

        Assert.Equal(HttpStatusCode.NoContent, earlier.StatusCode);
        Assert.NotNull(now);
        Assert.Equal(1, Assert.Single(now.Groups).Count);
        Assert.InRange(now.EvaluatedAt, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Resume_PaceThatReachesTheHorizon_ResumesWhatFitsAndAcceptsItsOwnContinuation()
    {
        FailPaths(Broken);
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        Guid[] broken =
        [
            await EnqueueWorkflow(client, Broken),
            await EnqueueWorkflow(client, Broken),
            await EnqueueWorkflow(client, Broken),
        ];
        foreach (var workflowId in broken)
            await WaitForStatus(workflowId, PersistentItemStatus.Failed);

        var horizon = ResumeFailedWorkflowsRequest.MaxReleaseDelay;
        var request = new ResumeFailedWorkflowsRequest
        {
            StepOperationId = Broken,
            HttpStatusCode = 500,
            FailedBefore = DateTimeOffset.UtcNow,
            Limit = 3,
            PerMinute = 1,
            ReleaseAfter = DateTimeOffset.UtcNow + horizon - TimeSpan.FromSeconds(90),
        };

        var first = await Resume(client, request, HttpStatusCode.Accepted);
        var second = await Resume(client, request with { ReleaseAfter = first.LastReleaseAt }, HttpStatusCode.OK);

        Assert.Single(first.Resumed);
        Assert.Equal(2, first.Remaining);
        Assert.NotNull(first.LastReleaseAt);
        Assert.True(first.LastReleaseAt <= first.ResumedAt + horizon);
        Assert.Equal(first.LastReleaseAt.Value.AddMinutes(1) - horizon, first.ContinueAt);
        Assert.Empty(second.Resumed);
        Assert.Equal(2, second.Remaining);
        Assert.Equal(first.ContinueAt, second.ContinueAt);
    }

    [Fact]
    public async Task Resume_MessageVariantWithACharacterOutsideTheBasicPlane_IsSelectedAsTheListReturnedIt()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        FailPath(Broken, () => "📦" + new string('x', 600));
        var failed = await EnqueueWorkflow(client, Broken);
        await WaitForStatus(failed, PersistentItemStatus.Failed);

        var failures = await client.GetFromJsonAsync<WorkflowFailureGroupListResponse>(
            $"{WorkflowsPath}/failures",
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(failures);
        var group = Assert.Single(failures.Groups);
        var variant = Assert.Single(group.MessageVariants);
        Assert.Contains("📦", variant.NormalizedMessage, StringComparison.Ordinal);
        Assert.Equal(ResumeFailedWorkflowsRequest.MaxNormalizedMessageLength + 1, variant.NormalizedMessage.Length);

        FailPaths();
        var resumed = await Resume(
            client,
            new ResumeFailedWorkflowsRequest
            {
                StepOperationId = group.StepOperationId,
                StepLabels = new Dictionary<string, string>(group.StepLabels),
                HttpStatusCode = group.HttpStatusCode,
                ErrorType = group.ErrorType,
                NormalizedMessage = variant.NormalizedMessage,
                FailedBefore = failures.EvaluatedAt,
                Limit = 10,
            },
            HttpStatusCode.Accepted
        );

        Assert.Equal([failed], resumed.Resumed);
    }

    [Theory]
    [InlineData("""{"httpStatusCode":500,"failedBefore":"2020-01-01T00:00:00Z","limit":1}""", "stepOperationId")]
    [InlineData("""{"stepOperationId":"/broken","limit":1}""", "failedBefore is required")]
    [InlineData("""{"stepOperationId":"/broken","failedBefore":"2999-01-01T00:00:00Z","limit":1}""", "future")]
    [InlineData(
        """{"stepOperationId":"/broken","failedFrom":"2020-01-02T00:00:00Z","failedBefore":"2020-01-01T00:00:00Z","limit":1}""",
        "failedFrom"
    )]
    [InlineData("""{"stepOperationId":"/broken","failedBefore":"2020-01-01T00:00:00Z"}""", "limit")]
    [InlineData("""{"stepOperationId":"/broken","failedBefore":"2020-01-01T00:00:00Z","limit":0}""", "limit")]
    [InlineData("""{"stepOperationId":"/broken","failedBefore":"2020-01-01T00:00:00Z","limit":1001}""", "limit")]
    [InlineData(
        """{"stepOperationId":"/broken","failedBefore":"2020-01-01T00:00:00Z","limit":1,"perMinute":0}""",
        "perMinute"
    )]
    [InlineData(
        """{"stepOperationId":"/broken","failedBefore":"2020-01-01T00:00:00Z","limit":1,"releaseAfter":"2020-01-01T00:00:00Z"}""",
        "releaseAfter needs perMinute"
    )]
    [InlineData(
        """{"stepOperationId":"/broken","failedBefore":"2020-01-01T00:00:00Z","limit":1,"perMinute":1,"releaseAfter":"2999-01-01T00:00:00Z"}""",
        "hours ahead"
    )]
    [InlineData(
        """{"stepOperationId":"/broken","failedBefore":"2020-01-01T00:00:00Z","limit":1,"messageContains":""}""",
        "messageContains"
    )]
    public async Task Resume_InvalidRequest_Returns400AndSaysWhy(string body, string expectedInDetail)
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(
            $"{WorkflowsPath}/resume",
            content,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken);
        Assert.Contains(expectedInDetail, problem?.Detail, StringComparison.Ordinal);
    }

    private static async Task<ResumeFailedWorkflowsResponse> Resume(
        HttpClient client,
        ResumeFailedWorkflowsRequest request,
        HttpStatusCode expectedStatus
    )
    {
        using var response = await client.PostAsJsonAsync(
            $"{WorkflowsPath}/resume",
            request,
            TestContext.Current.CancellationToken
        );
        Assert.Equal(expectedStatus, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<ResumeFailedWorkflowsResponse>(
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(body);
        return body;
    }

    /// <summary>
    /// Makes exactly these paths answer 500. Every other path answers 200.
    /// </summary>
    private void FailPaths(params string[] paths)
    {
        _wireMock.Reset();
        _wireMock
            .Given(Request.Create().UsingAnyMethod())
            .AtPriority(int.MaxValue)
            .RespondWith(Response.Create().WithStatusCode(200));
        foreach (var path in paths)
        {
            _wireMock
                .Given(Request.Create().WithPath(path).UsingAnyMethod())
                .AtPriority(1)
                .RespondWith(Response.Create().WithStatusCode(500));
        }
    }

    /// <summary>
    /// Makes this path answer 500 with a body from <paramref name="body"/>, called once per request.
    /// </summary>
    private void FailPath(string path, Func<string> body)
    {
        FailPaths();
        _wireMock
            .Given(Request.Create().WithPath(path).UsingAnyMethod())
            .AtPriority(1)
            .RespondWith(Response.Create().WithStatusCode(500).WithBody(_ => body()));
    }

    private EngineWebApplicationFactory<Program> CreateFactory() =>
        new(
            _postgres.GetConnectionString(),
            builder =>
            {
                builder.UseSetting("EngineSettings:Concurrency:MaxWorkers", "5");
                builder.UseSetting("EngineSettings:DefaultStepRetryStrategy:MaxRetries", "0");
            }
        );

    private async Task<Guid> EnqueueWorkflow(HttpClient client, string path)
    {
        var request = new WorkflowEnqueueRequest
        {
            Context = JsonSerializer.SerializeToElement(new { test = "bulk-resume" }),
            Workflows =
            [
                new WorkflowRequest
                {
                    OperationId = "bulk-resume-test",
                    Steps =
                    [
                        new StepRequest
                        {
                            OperationId = path,
                            Command = WebhookCommand.Create(
                                new WebhookCommandData { Uri = $"http://localhost:{_wireMock.Port}{path}" }
                            ),
                        },
                    ],
                },
            ],
        };

        using var msg = new HttpRequestMessage(HttpMethod.Post, WorkflowsPath)
        {
            Content = JsonContent.Create(request),
        };
        msg.Headers.Add(WorkflowMetadataConstants.Headers.IdempotencyKey, $"idem-{Guid.NewGuid()}");

        using var response = await client.SendAsync(msg, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<WorkflowEnqueueResponse.Accepted>(
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(body);
        return body.Workflows.Single().DatabaseId;
    }

    private async Task WaitForStatus(Guid workflowId, PersistentItemStatus expectedStatus)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            cts.Token.ThrowIfCancellationRequested();

            await using var context = CreateDbContext();
            var status = await context
                .Workflows.Where(w => w.Id == workflowId)
                .Select(w => w.Status)
                .SingleOrDefaultAsync(cts.Token);

            if (status == expectedStatus)
                return;

            await Task.Delay(50, cts.Token);
        }
    }

    private EngineDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<EngineDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options;
        return new EngineDbContext(options);
    }
}
