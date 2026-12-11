using System.Net;
using System.Text.Json;
using WorkflowEngine.App.Commands.AppCommand;
using WorkflowEngine.App.Tests.Fixtures;
using WorkflowEngine.Models;
using WorkflowEngine.Models.Abstractions;

namespace WorkflowEngine.App.Tests.Commands.AppCommand;

/// <summary>
/// Unit tests for <see cref="App.Commands.AppCommand.AppCommand.Execute"/>
/// called directly via <see cref="ICommand"/>, backed by a mocked HTTP handler.
/// </summary>
public class AppCommandExecutionTests
{
    private static AppCommandData CreateCommandData(string commandKey, string? payload = null) =>
        new() { CommandKey = commandKey, Payload = payload };

    private static CommandDefinition CreateCommand(string commandKey, string? payload = null) =>
        App.Commands.AppCommand.AppCommand.Create(CreateCommandData(commandKey, payload));

    [Fact]
    public async Task Execute_SuccessResponse_ReturnsSuccess()
    {
        using var fixture = AppCommandTestFixture.Create();
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.Success, result.Status);
        Assert.Single(fixture.HttpHandler.Requests);
        Assert.Equal(HttpMethod.Post, fixture.HttpHandler.Requests[0].Method);
    }

    [Fact]
    public async Task Execute_SendsCorrectPayload()
    {
        using var fixture = AppCommandTestFixture.Create();
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command", payload: "test-payload-data");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command", "test-payload-data"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.Success, result.Status);
        Assert.Single(fixture.HttpHandler.Requests);

        var captured = fixture.HttpHandler.Requests[0];
        Assert.NotNull(captured.Body);

        var payload = JsonSerializer.Deserialize<AppCallbackPayload>(captured.Body);
        Assert.NotNull(payload);
        Assert.Equal("test-command", payload.CommandKey);
        Assert.Equal("test-user-123", payload.Actor?.OrgId);
        Assert.Equal("test-payload-data", payload.Payload);
        using JsonDocument document = JsonDocument.Parse(captured.Body);
        Assert.False(document.RootElement.TryGetProperty("lockToken", out _));
    }

    [Fact]
    public async Task Execute_SendsStepIdentityAndScheduledExecutionReferenceTime()
    {
        using var fixture = AppCommandTestFixture.Create();
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var stepId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var createdAt = new DateTimeOffset(2026, 7, 20, 8, 15, 0, TimeSpan.Zero);
        var startAt = new DateTimeOffset(2026, 7, 21, 10, 30, 0, TimeSpan.FromHours(2));
        var step = AppCommandTestFixture.CreateStep(
            CreateCommand("test-command"),
            databaseId: stepId,
            createdAt: createdAt
        );
        var workflow = AppCommandTestFixture.CreateWorkflow(step, startAt);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.Success, result.Status);
        var captured = Assert.Single(fixture.HttpHandler.Requests);
        Assert.Equal(
            stepId.ToString(),
            Assert.Single(captured.Headers[WorkflowMetadataConstants.Headers.IdempotencyKey])
        );
        var payload = JsonSerializer.Deserialize<AppCallbackPayload>(captured.Body!);
        Assert.NotNull(payload);
        Assert.Equal(startAt, payload.ExecutionReferenceTime);
        Assert.NotEqual(createdAt, payload.ExecutionReferenceTime);
    }

    [Fact]
    public async Task Execute_ImmediateWorkflowUsesPersistedStepCreatedAt()
    {
        using var fixture = AppCommandTestFixture.Create();
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var createdAt = new DateTimeOffset(2026, 7, 20, 8, 15, 0, TimeSpan.Zero);
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"), createdAt: createdAt);
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.Success, result.Status);
        var captured = Assert.Single(fixture.HttpHandler.Requests);
        var payload = JsonSerializer.Deserialize<AppCallbackPayload>(captured.Body!);
        Assert.NotNull(payload);
        Assert.Equal(createdAt, payload.ExecutionReferenceTime);
    }

    [Fact]
    public async Task Execute_RetryOfSamePersistedStepKeepsIdentityAndExecutionReferenceTime()
    {
        using var fixture = AppCommandTestFixture.Create();
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var stepId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var createdAt = new DateTimeOffset(2026, 7, 20, 8, 15, 0, TimeSpan.Zero);
        var step = AppCommandTestFixture.CreateStep(
            CreateCommand("test-command"),
            databaseId: stepId,
            createdAt: createdAt
        );
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var firstResult = await command.Execute(context, TestContext.Current.CancellationToken);
        var retryResult = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.Success, firstResult.Status);
        Assert.Equal(ExecutionStatus.Success, retryResult.Status);
        Assert.Equal(2, fixture.HttpHandler.Requests.Count);
        foreach (var captured in fixture.HttpHandler.Requests)
        {
            Assert.Equal(
                stepId.ToString(),
                Assert.Single(captured.Headers[WorkflowMetadataConstants.Headers.IdempotencyKey])
            );
            var payload = JsonSerializer.Deserialize<AppCallbackPayload>(captured.Body!);
            Assert.NotNull(payload);
            Assert.Equal(createdAt, payload.ExecutionReferenceTime);
        }
    }

    [Fact]
    public async Task Execute_ReplaysCallbackTokenAsBearerToken()
    {
        using var fixture = AppCommandTestFixture.Create();
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.Success, result.Status);
        var captured = fixture.HttpHandler.Requests[0];
        Assert.True(captured.Headers.TryGetValue("Authorization", out var authValues));
        Assert.Equal("Bearer test-callback-token", Assert.Single(authValues));
        Assert.False(captured.Headers.ContainsKey("Altinn-Workflow-Callback-Token"));
    }

    [Fact]
    public async Task Execute_PreservesFullActorIdentity_AcrossContextRoundTrip()
    {
        // Regression guard for the "preserve actor identity across handoff" path.
        // The engine must round-trip ALL actor identity fields, not just a single identity + language.
        // App.Core relies on the full actor (ProcessEngine.CreatePlatformUser) to attribute instance
        // events to the originating user/system user in dependent process continuations.
        using var fixture = AppCommandTestFixture.Create();
        var command = GetAppCommand(fixture);

        var richActor = new Actor
        {
            UserId = 1337,
            OrgId = "ttd",
            AuthenticationLevel = 3,
            NationalIdentityNumber = "01017012345",
            SystemUserId = Guid.Parse("11111111-2222-3333-4444-555555555555"),
            SystemUserOwnerOrgNo = "310702641",
            SystemUserName = "Test system user",
            Language = "nb",
        };

        // Simulate the real handoff: App.Core serializes the context, the engine stores it as an
        // opaque JsonElement and deserializes it back into its own typed AppWorkflowContext.
        var contextElement = JsonSerializer.SerializeToElement(
            new AppWorkflowContext
            {
                Actor = richActor,
                Org = "ttd",
                App = "test-app",
                InstanceOwnerPartyId = 12345,
                InstanceGuid = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
                CallbackToken = "test-callback-token",
            }
        );
        var roundTrippedContext = contextElement.Deserialize<AppWorkflowContext>();
        Assert.NotNull(roundTrippedContext);

        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(
            workflow,
            step,
            data,
            workflowContext: roundTrippedContext
        );

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.Success, result.Status);
        var captured = fixture.HttpHandler.Requests[0];
        var payload = JsonSerializer.Deserialize<AppCallbackPayload>(captured.Body!);

        Assert.NotNull(payload);
        Assert.NotNull(payload.Actor);
        Assert.Equal(1337, payload.Actor.UserId);
        Assert.Equal("ttd", payload.Actor.OrgId);
        Assert.Equal(3, payload.Actor.AuthenticationLevel);
        Assert.Equal("01017012345", payload.Actor.NationalIdentityNumber);
        Assert.Equal(Guid.Parse("11111111-2222-3333-4444-555555555555"), payload.Actor.SystemUserId);
        Assert.Equal("310702641", payload.Actor.SystemUserOwnerOrgNo);
        Assert.Equal("Test system user", payload.Actor.SystemUserName);
        Assert.Equal("nb", payload.Actor.Language);
    }

    [Fact]
    public async Task Execute_UsesCommandKeyAsRelativeUri()
    {
        using var fixture = AppCommandTestFixture.Create();
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("my-callback-path");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("my-callback-path"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        await command.Execute(context, TestContext.Current.CancellationToken);

        var captured = fixture.HttpHandler.Requests[0];
        Assert.Contains("my-callback-path", captured.RequestUri.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Execute_ExpandsEndpointUrlTemplate()
    {
        using var fixture = AppCommandTestFixture.Create();
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        await command.Execute(context, TestContext.Current.CancellationToken);

        var captured = fixture.HttpHandler.Requests[0];
        var url = captured.RequestUri.ToString();
        // The template {Org}/{App} should be replaced with context values
        Assert.Contains("ttd", url, StringComparison.Ordinal);
        Assert.Contains("test-app", url, StringComparison.Ordinal);
        Assert.DoesNotContain("{Org}", url, StringComparison.Ordinal);
        Assert.DoesNotContain("{App}", url, StringComparison.Ordinal);
    }

    // --- Error handling: retryable vs non-retryable ---

    [Fact]
    public async Task Execute_500_ReturnsRetryableError()
    {
        using var fixture = AppCommandTestFixture.Create();
        fixture.HttpHandler.ResponseStatusCode = HttpStatusCode.InternalServerError;
        fixture.HttpHandler.ResponseContent = "Internal Server Error";
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.RetryableError, result.Status);
        Assert.Contains("InternalServerError", result.Message, StringComparison.Ordinal);
        Assert.Equal(500, result.HttpStatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    [InlineData(HttpStatusCode.RequestTimeout)] // 408 — retryable despite being 4xx
    [InlineData((HttpStatusCode)418)] // 418 — retryable despite being 4xx
    [InlineData((HttpStatusCode)429)] // 429 Too Many Requests — retryable despite being 4xx
    public async Task Execute_RetryableStatusCodes_ReturnsRetryableError(HttpStatusCode statusCode)
    {
        using var fixture = AppCommandTestFixture.Create();
        fixture.HttpHandler.ResponseStatusCode = statusCode;
        fixture.HttpHandler.ResponseContent = "Error";
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.RetryableError, result.Status);
        Assert.Equal((int)statusCode, result.HttpStatusCode);
    }

    // 404 is not here: whether it is retried depends on the body, see the tests below.
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData((HttpStatusCode)422)] // Unprocessable Entity
    public async Task Execute_NonRetryable4xx_ReturnsCriticalError(HttpStatusCode statusCode)
    {
        using var fixture = AppCommandTestFixture.Create();
        fixture.HttpHandler.ResponseStatusCode = statusCode;
        fixture.HttpHandler.ResponseContent = "Client error";
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.CriticalError, result.Status);
        Assert.Contains("client error", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal((int)statusCode, result.HttpStatusCode);
    }

    // The problem details the app's callback controller answers with when it has no command for the key.
    [Fact]
    public async Task Execute_NotFoundWithNonRetryableMarker_ReturnsCriticalError()
    {
        using var fixture = AppCommandTestFixture.Create();
        fixture.HttpHandler.ResponseStatusCode = HttpStatusCode.NotFound;
        fixture.HttpHandler.ResponseContent = """
            {"title": "Command Not Found", "status": 404, "detail": "Workflow app command not found.", "nonRetryable": true}
            """;
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.CriticalError, result.Status);
        Assert.Contains("Command Not Found", result.Message, StringComparison.Ordinal);
        Assert.Equal(404, result.HttpStatusCode);
    }

    // What a pod on an app version without callbacks, an ingress or Localtest may answer when no route matched.
    [Theory]
    // Problem details without the marker
    [InlineData("""{"title": "Not Found", "status": 404}""")]
    [InlineData("""{"title": "Not Found", "status": 404, "nonRetryable": false}""")]
    [InlineData("""{"title": "Not Found", "status": 404, "nonRetryable": "true"}""")]
    [InlineData("""[{"nonRetryable": true}]""")]
    // No JSON at all
    [InlineData("")]
    [InlineData("<html><body><h1>404 Not Found</h1></body></html>")]
    [InlineData("Not Found")]
    [InlineData("""{"title": "Command Not Found", "nonRetryable": tr""")]
    public async Task Execute_NotFoundWithoutNonRetryableMarker_ReturnsRetryableError(string body)
    {
        using var fixture = AppCommandTestFixture.Create();
        fixture.HttpHandler.ResponseStatusCode = HttpStatusCode.NotFound;
        fixture.HttpHandler.ResponseContent = body;
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.RetryableError, result.Status);
        Assert.Contains("no callback route matched", result.Message, StringComparison.Ordinal);
        Assert.Equal(404, result.HttpStatusCode);
    }

    // --- Error type ---

    // What the app's callback controller answers with when a command throws: the same title for every instance
    // the bug hits, and a trace id and detail that differ.
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, ExecutionStatus.RetryableError)]
    [InlineData((HttpStatusCode)422, ExecutionStatus.CriticalError)]
    public async Task Execute_ProblemDetailsFailure_NamesTheTitleAsErrorType(
        HttpStatusCode statusCode,
        ExecutionStatus expectedStatus
    )
    {
        using var fixture = AppCommandTestFixture.Create();
        fixture.HttpHandler.ResponseStatusCode = statusCode;
        fixture.HttpHandler.ResponseContent = """
            {"title": "System.NullReferenceException", "detail": "Object reference not set for instance 512/abc.", "traceId": "00-4bf9-01"}
            """;
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(expectedStatus, result.Status);
        Assert.Equal("System.NullReferenceException", result.ErrorType);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html><body><h1>502 Bad Gateway</h1></body></html>")]
    [InlineData("""{"detail": "No title here."}""")]
    [InlineData("""{"title": 500}""")]
    [InlineData("""["System.NullReferenceException"]""")]
    public async Task Execute_FailureWithoutProblemTitle_NamesNoErrorType(string body)
    {
        using var fixture = AppCommandTestFixture.Create();
        fixture.HttpHandler.ResponseStatusCode = HttpStatusCode.BadGateway;
        fixture.HttpHandler.ResponseContent = body;
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.RetryableError, result.Status);
        Assert.Null(result.ErrorType);
    }

    // --- StateOut handling ---

    [Fact]
    public async Task Execute_SuccessWithStateInResponse_ReturnsState()
    {
        using var fixture = AppCommandTestFixture.Create();
        fixture.HttpHandler.ResponseContent = """{"state": "next-step-state"}""";
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.Success, result.Status);
        Assert.Equal("next-step-state", result.StateOut);
        Assert.Null(step.StateOut);
    }

    [Fact]
    public async Task Execute_DeferWithStateInResponse_ReturnsDeferralWithState()
    {
        using var fixture = AppCommandTestFixture.Create();
        fixture.HttpHandler.ResponseContent = """
            {"state": "carried-state", "defer": {"delay": "00:00:30", "reason": "waiting for receipt"}}
            """;
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.Deferred, result.Status);
        Assert.Equal(TimeSpan.FromSeconds(30), result.DeferDelay);
        Assert.Equal("waiting for receipt", result.Message);
        Assert.Equal("carried-state", result.StateOut);
        Assert.Null(step.StateOut);
    }

    [Fact]
    public async Task Execute_SuccessWithEmptyBody_ReturnsNoState()
    {
        using var fixture = AppCommandTestFixture.Create();
        fixture.HttpHandler.ResponseContent = "";
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.Success, result.Status);
        Assert.Null(result.StateOut);
    }

    [Fact]
    public async Task Execute_SuccessWithNullStateInResponse_ReturnsNoState()
    {
        using var fixture = AppCommandTestFixture.Create();
        fixture.HttpHandler.ResponseContent = """{"state": null}""";
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.Success, result.Status);
        Assert.Null(result.StateOut);
    }

    [Fact]
    public async Task Execute_SuccessWithInvalidJson_ReturnsCriticalError()
    {
        using var fixture = AppCommandTestFixture.Create();
        fixture.HttpHandler.ResponseContent = "not-json{{{";
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.CriticalError, result.Status);
        Assert.Contains("invalid response body", result.Message, StringComparison.OrdinalIgnoreCase);
        // Only failure-classifying HTTP branches carry a status code; this is a 2xx response with a
        // bad body, so the error is not an HTTP transport failure and the code stays null.
        Assert.Null(result.HttpStatusCode);
    }

    // --- StateIn / payload completeness ---

    [Fact]
    public async Task Execute_IncludesStateInPayload()
    {
        using var fixture = AppCommandTestFixture.Create();
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data, stateIn: "previous-state");

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.Success, result.Status);
        Assert.Single(fixture.HttpHandler.Requests);

        var captured = fixture.HttpHandler.Requests[0];
        Assert.NotNull(captured.Body);

        var payload = JsonSerializer.Deserialize<AppCallbackPayload>(captured.Body);
        Assert.NotNull(payload);
        Assert.Equal("previous-state", payload.State);
    }

    [Fact]
    public async Task Execute_SendsCorrectPayload_IncludesWorkflowIdAndState()
    {
        using var fixture = AppCommandTestFixture.Create();
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command", payload: "test-payload-data");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command", "test-payload-data"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data);

        var result = await command.Execute(context, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionStatus.Success, result.Status);
        var captured = fixture.HttpHandler.Requests[0];
        var payload = JsonSerializer.Deserialize<AppCallbackPayload>(captured.Body!);

        Assert.NotNull(payload);
        Assert.Equal(workflow.DatabaseId, payload.WorkflowId);
        Assert.Null(payload.State); // First step with no StateIn → null
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Execute_SendsWhetherAnEarlierAttemptIsUnsettled(bool earlierAttemptUnsettled)
    {
        using var fixture = AppCommandTestFixture.Create();
        var command = GetAppCommand(fixture);
        var data = CreateCommandData("test-command");
        var step = AppCommandTestFixture.CreateStep(CreateCommand("test-command"));
        var workflow = AppCommandTestFixture.CreateWorkflow(step);
        var context = AppCommandTestFixture.CreateExecutionContext(workflow, step, data) with
        {
            EarlierAttemptUnsettled = earlierAttemptUnsettled,
        };

        await command.Execute(context, TestContext.Current.CancellationToken);

        var payload = JsonSerializer.Deserialize<AppCallbackPayload>(fixture.HttpHandler.Requests[0].Body!);
        Assert.NotNull(payload);
        Assert.Equal(earlierAttemptUnsettled, payload.EarlierAttemptUnsettled);
    }

    private static ICommand GetAppCommand(AppCommandTestFixture fixture) => fixture.GetAppCommand();
}
