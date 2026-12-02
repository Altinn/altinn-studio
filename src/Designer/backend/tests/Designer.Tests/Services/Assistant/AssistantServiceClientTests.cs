using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Models.Assistant;
using Altinn.Studio.Designer.Services.Implementation.Assistant;
using Microsoft.Extensions.Options;
using Microsoft.Rest.TransientFaultHandling;
using Moq;
using Moq.Protected;
using Xunit;

namespace Designer.Tests.Services.Assistant;

public class AssistantServiceClientTests
{
    private const string AgentUrl = "http://altinn-altinity-agents";
    private const string ExpectedCleanupUrl = $"{AgentUrl}/api/traces/delete-expired";

    [Fact]
    public async Task TriggerTraceCleanupAsync_PostsToCleanupEndpoint()
    {
        HttpRequestMessage capturedRequest = null;
        AssistantServiceClient client = CreateClient(HttpStatusCode.OK, request => capturedRequest = request);

        await client.TriggerTraceCleanupAsync(CancellationToken.None);

        Assert.NotNull(capturedRequest);
        Assert.Equal(HttpMethod.Post, capturedRequest.Method);
        Assert.Equal(ExpectedCleanupUrl, capturedRequest.RequestUri!.ToString());
    }

    [Fact]
    public async Task TriggerTraceCleanupAsync_ThrowsOnNonSuccess()
    {
        AssistantServiceClient client = CreateClient(HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.TriggerTraceCleanupAsync(CancellationToken.None));
    }

    [Fact]
    public async Task StartWorkflow_PostsTheRequestInTheAssistantsFormat()
    {
        HttpRequestMessage capturedRequest = null;
        JsonElement capturedBody = default;
        AssistantServiceClient client = CreateClient(
            HttpStatusCode.OK,
            request =>
            {
                capturedRequest = request;
                capturedBody = JsonSerializer.Deserialize<JsonElement>(request.Content!.ReadAsStringAsync().Result);
            }
        );
        var request = new AssistantWorkflowStartRequest(
            SessionId: "session-1",
            Goal: "Lag et skjema",
            Org: "ttd",
            App: "app",
            Files: [new AssistantWorkflowFile("App/config/texts/resource.nb.json", "{}"u8.ToArray())],
            Branch: "master",
            AllowAppChanges: true,
            CostOrg: "ttd",
            Attachments: [new AssistantWorkflowAttachment("krav.pdf", "application/pdf", 4, "test"u8.ToArray())]
        );

        await client.StartWorkflow(request, "testUser", "api-key", CancellationToken.None);

        Assert.Equal(HttpMethod.Post, capturedRequest.Method);
        Assert.Equal($"{AgentUrl}/api/agent/start", capturedRequest.RequestUri!.ToString());
        Assert.Equal("api-key", capturedRequest.Headers.GetValues("X-Api-Key").Single());
        Assert.Equal("testUser", capturedRequest.Headers.GetValues("X-Developer").Single());
        Assert.Equal("session-1", capturedRequest.Headers.GetValues("X-Session-Id").Single());
        Assert.Equal("session-1", capturedBody.GetProperty("session_id").GetString());
        Assert.Equal("ttd", capturedBody.GetProperty("org").GetString());
        Assert.Equal("app", capturedBody.GetProperty("app").GetString());
        Assert.Equal("master", capturedBody.GetProperty("branch").GetString());
        JsonElement file = Assert.Single(capturedBody.GetProperty("files").EnumerateArray());
        Assert.Equal("App/config/texts/resource.nb.json", file.GetProperty("path").GetString());
        Assert.Equal("e30=", file.GetProperty("dataBase64").GetString());
        Assert.True(capturedBody.GetProperty("allow_app_changes").GetBoolean());
        Assert.Equal("ttd", capturedBody.GetProperty("cost_org").GetString());
        JsonElement attachment = Assert.Single(capturedBody.GetProperty("attachments").EnumerateArray());
        Assert.Equal("application/pdf", attachment.GetProperty("mimeType").GetString());
        Assert.Equal("dGVzdA==", attachment.GetProperty("dataBase64").GetString());
    }

    [Fact]
    public async Task CancelWorkflow_PostsToTheSessionsCancelEndpointWithTheDeveloper()
    {
        HttpRequestMessage capturedRequest = null;
        AssistantServiceClient client = CreateClient(HttpStatusCode.OK, request => capturedRequest = request);

        await client.CancelWorkflow("testUser", "session-1", CancellationToken.None);

        Assert.Equal(HttpMethod.Post, capturedRequest.Method);
        Assert.Equal($"{AgentUrl}/api/agent/cancel/session-1", capturedRequest.RequestUri!.ToString());
        // The assistant service rejects a cancel request that does not identify the developer.
        Assert.Equal("testUser", capturedRequest.Headers.GetValues("X-Developer").Single());
    }

    [Fact]
    public async Task RespondToPermission_PostsTheAnswerToTheSessionsPermissionEndpoint()
    {
        HttpRequestMessage capturedRequest = null;
        JsonElement capturedBody = default;
        AssistantServiceClient client = CreateClient(
            HttpStatusCode.OK,
            request =>
            {
                capturedRequest = request;
                capturedBody = JsonSerializer.Deserialize<JsonElement>(request.Content!.ReadAsStringAsync().Result);
            }
        );

        await client.RespondToPermission("testUser", "session-1", "request-1", true, CancellationToken.None);

        Assert.Equal($"{AgentUrl}/api/agent/permission/session-1", capturedRequest.RequestUri!.ToString());
        Assert.Equal("testUser", capturedRequest.Headers.GetValues("X-Developer").Single());
        Assert.Equal("request-1", capturedBody.GetProperty("request_id").GetString());
        Assert.True(capturedBody.GetProperty("granted").GetBoolean());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task CancelWorkflow_ThrowsWithTheStatusOfAClientError(HttpStatusCode statusCode)
    {
        AssistantServiceClient client = CreateClient(statusCode);

        var exception = await Assert.ThrowsAsync<HttpRequestWithStatusException>(() =>
            client.CancelWorkflow("testUser", "session-1", CancellationToken.None)
        );

        // GlobalExceptionHandler gives the browser this status.
        Assert.Equal(statusCode, exception.StatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task CancelWorkflow_ThrowsAServerErrorForOtherFailures(HttpStatusCode statusCode)
    {
        AssistantServiceClient client = CreateClient(statusCode);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.CancelWorkflow("testUser", "session-1", CancellationToken.None)
        );
    }

    [Theory]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task StartWorkflow_LeavesTheResponseBodyOutOfTheException(HttpStatusCode statusCode)
    {
        const string ResponseBody = """{"detail":[{"input":{"goal":"Lag et skjema"}}]}""";
        AssistantServiceClient client = CreateClient(statusCode, responseBody: ResponseBody);
        var request = new AssistantWorkflowStartRequest(
            SessionId: "session-1",
            Goal: "Lag et skjema",
            Org: "ttd",
            App: "app",
            Files: [],
            Branch: "main",
            AllowAppChanges: false,
            CostOrg: "ttd",
            Attachments: []
        );

        HttpRequestException exception = await Assert.ThrowsAnyAsync<HttpRequestException>(() =>
            client.StartWorkflow(request, "testUser", "api-key", CancellationToken.None)
        );

        Assert.DoesNotContain("Lag et skjema", exception.Message);
    }

    [Fact]
    public void Constructor_SetsTheTimeoutFromTheSettings()
    {
        using HttpClient httpClient = new();
        IOptions<AssistantSettings> settings = Options.Create(
            new AssistantSettings { AgentUrl = AgentUrl, TimeoutSeconds = 300 }
        );

        _ = new AssistantServiceClient(httpClient, settings);

        Assert.Equal(TimeSpan.FromSeconds(300), httpClient.Timeout);
    }

    private static AssistantServiceClient CreateClient(
        HttpStatusCode statusCode,
        Action<HttpRequestMessage> onRequest = null,
        string responseBody = ""
    )
    {
        Mock<HttpMessageHandler> mockHandler = new(MockBehavior.Strict);
        mockHandler
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>()
            )
            .Callback<HttpRequestMessage, CancellationToken>((request, _) => onRequest?.Invoke(request))
            .ReturnsAsync(
                new HttpResponseMessage { StatusCode = statusCode, Content = new StringContent(responseBody) }
            );

        HttpClient httpClient = new(mockHandler.Object);
        IOptions<AssistantSettings> settings = Options.Create(new AssistantSettings { AgentUrl = AgentUrl });
        return new AssistantServiceClient(httpClient, settings);
    }
}
