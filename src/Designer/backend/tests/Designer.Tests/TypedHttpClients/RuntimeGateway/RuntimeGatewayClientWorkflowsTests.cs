using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.TypedHttpClients.RuntimeGateway;
using Moq;
using Moq.Protected;
using Xunit;
using RuntimeGatewayServices = Altinn.Studio.Designer.TypedHttpClients.RuntimeGateway.ServiceCollectionExtensions;

namespace Designer.Tests.TypedHttpClients.RuntimeGateway;

public class RuntimeGatewayClientWorkflowsTests
{
    private const string Org = "ttd";
    private const string App = "my-app";

    // The hosted app cluster pattern is authority-only ("https://{org}.{appPrefix}.{hostName}"), so
    // Uri canonicalizes it with a trailing slash — exactly as in production. Every expected URL below
    // is asserted in full, so a stray "//" in the join is a failing test rather than something nginx
    // quietly papers over.
    private const string ClusterBaseUrl = "https://ttd.apps.at23.altinn.cloud";
    private const string CanonicalClusterBaseUrl = ClusterBaseUrl + "/";

    private const string WorkflowsBasePath = "runtime/gateway/api/v1/workflows/apps/my-app";

    private static readonly AltinnEnvironment s_environment = AltinnEnvironment.FromName("at23");

    private readonly Mock<HttpMessageHandler> _messageHandlerMock = new();
    private readonly Mock<IEnvironmentsService> _environmentsServiceMock = new();
    private readonly RuntimeGatewayClient _client;
    private HttpRequestMessage _capturedRequest;
    private string _capturedBody;

    public RuntimeGatewayClientWorkflowsTests()
    {
        _messageHandlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>()
            )
            .Callback<HttpRequestMessage, CancellationToken>(
                (request, _) =>
                {
                    _capturedRequest = request;
                    // Read now: the client disposes the request, body included, once it has been sent.
                    _capturedBody = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
                }
            )
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });

        var httpClientFactoryMock = new Mock<IHttpClientFactory>();
        httpClientFactoryMock
            .Setup(factory => factory.CreateClient(RuntimeGatewayServices.WorkflowsHttpClientName))
            .Returns(() => new HttpClient(_messageHandlerMock.Object, disposeHandler: false));

        _environmentsServiceMock
            .Setup(service => service.GetAppClusterUri(Org, s_environment.Name, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Uri(ClusterBaseUrl));

        _client = new RuntimeGatewayClient(
            httpClientFactoryMock.Object,
            new GeneralSettings(),
            _environmentsServiceMock.Object
        );
    }

    private void AssertRequest(HttpMethod expectedMethod, string expectedPathAndQuery) =>
        AssertRequest(expectedMethod, CanonicalClusterBaseUrl, expectedPathAndQuery);

    private void AssertRequest(HttpMethod expectedMethod, string expectedBaseUrl, string expectedPathAndQuery)
    {
        Assert.NotNull(_capturedRequest);
        Assert.Equal(expectedMethod, _capturedRequest.Method);
        Assert.Equal($"{expectedBaseUrl}{expectedPathAndQuery}", _capturedRequest.RequestUri.AbsoluteUri);
    }

    [Fact]
    public void HostedClusterAddress_IsTrailingSlashCanonical()
    {
        // Guards the premise of the assertions above: the production pattern really does produce a
        // trailing slash, so the join has to cope with it.
        Assert.Equal(CanonicalClusterBaseUrl, new Uri(ClusterBaseUrl).AbsoluteUri);
    }

    [Fact]
    public async Task WorkflowRequests_JoinTrailingSlashClusterAddressWithoutDoubleSlash()
    {
        using var response = await _client.GetWorkflowAsync(
            Org,
            App,
            s_environment,
            Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"),
            CancellationToken.None
        );

        Assert.DoesNotContain("//runtime", _capturedRequest.RequestUri.AbsoluteUri, StringComparison.Ordinal);
        AssertRequest(
            HttpMethod.Get,
            $"{WorkflowsBasePath}/workflows/0f8fad5b-d9cb-469f-a165-70867728950e?includeState=false"
        );
    }

    [Fact]
    public async Task WorkflowRequests_PreserveThePathOfAClusterAddressWithoutTrailingSlash()
    {
        // The local development pattern carries a path and no trailing slash. Joining must not eat
        // the last segment, so a relative-Uri join is not an option here.
        const string localClusterBaseUrl = "http://host.docker.internal:6161/apps/ttd/at23";
        _environmentsServiceMock
            .Setup(service => service.GetAppClusterUri(Org, s_environment.Name, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Uri(localClusterBaseUrl));

        using var response = await _client.GetWorkflowCollectionsAsync(
            Org,
            App,
            s_environment,
            keys: null,
            failures: null,
            cursor: null,
            pageSize: null,
            CancellationToken.None
        );

        AssertRequest(HttpMethod.Get, $"{localClusterBaseUrl}/", $"{WorkflowsBasePath}/collections");
    }

    [Fact]
    public async Task GetWorkflowCollectionsAsync_EncodesRepeatableKeysAndQueryValues()
    {
        using var response = await _client.GetWorkflowCollectionsAsync(
            Org,
            App,
            s_environment,
            keys: ["0f8fad5b-d9cb-469f-a165-70867728950e", "key/with slash"],
            failures: "Any",
            cursor: "cursor value",
            pageSize: 25,
            CancellationToken.None
        );

        AssertRequest(
            HttpMethod.Get,
            $"{WorkflowsBasePath}/collections"
                + "?key=0f8fad5b-d9cb-469f-a165-70867728950e&key=key%2Fwith%20slash"
                + "&failures=Any&cursor=cursor%20value&pageSize=25"
        );
    }

    [Fact]
    public async Task GetWorkflowCollectionsAsync_WithoutQueryParameters_SendsBareRequest()
    {
        using var response = await _client.GetWorkflowCollectionsAsync(
            Org,
            App,
            s_environment,
            keys: null,
            failures: null,
            cursor: null,
            pageSize: null,
            CancellationToken.None
        );

        AssertRequest(HttpMethod.Get, $"{WorkflowsBasePath}/collections");
    }

    [Fact]
    public async Task GetWorkflowCollectionAsync_EscapesKeyPathSegment()
    {
        using var response = await _client.GetWorkflowCollectionAsync(
            Org,
            App,
            s_environment,
            key: "key/with slash",
            CancellationToken.None
        );

        AssertRequest(HttpMethod.Get, $"{WorkflowsBasePath}/collections/key%2Fwith%20slash");
    }

    [Fact]
    public async Task GetWorkflowsAsync_EncodesRepeatableStatusAndLabelFilters()
    {
        using var response = await _client.GetWorkflowsAsync(
            Org,
            App,
            s_environment,
            collectionKey: "0f8fad5b-d9cb-469f-a165-70867728950e",
            statuses: ["Failed", "AwaitingRetry"],
            labels: ["step:pdf", "kind:head"],
            role: "Primary",
            cursor: "c1",
            pageSize: 10,
            CancellationToken.None
        );

        AssertRequest(
            HttpMethod.Get,
            $"{WorkflowsBasePath}/workflows"
                + "?collectionKey=0f8fad5b-d9cb-469f-a165-70867728950e"
                + "&status=Failed&status=AwaitingRetry&label=step%3Apdf&label=kind%3Ahead"
                + "&role=Primary&cursor=c1&pageSize=10&includeState=false"
        );
    }

    [Fact]
    public async Task GetWorkflowAsync_TargetsWorkflowById()
    {
        var workflowId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

        using var response = await _client.GetWorkflowAsync(
            Org,
            App,
            s_environment,
            workflowId,
            CancellationToken.None
        );

        AssertRequest(HttpMethod.Get, $"{WorkflowsBasePath}/workflows/{workflowId}?includeState=false");
    }

    [Theory]
    [InlineData(true, "true")]
    [InlineData(false, "false")]
    public async Task ResumeWorkflowAsync_PostsWithExplicitCascade(bool cascade, string expectedCascadeValue)
    {
        var workflowId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

        using var response = await _client.ResumeWorkflowAsync(
            Org,
            App,
            s_environment,
            workflowId,
            cascade,
            CancellationToken.None
        );

        AssertRequest(
            HttpMethod.Post,
            $"{WorkflowsBasePath}/workflows/{workflowId}/resume?cascade={expectedCascadeValue}"
        );
    }

    [Fact]
    public async Task NudgeWorkflowAsync_PostsToNudge()
    {
        var workflowId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

        using var response = await _client.NudgeWorkflowAsync(
            Org,
            App,
            s_environment,
            workflowId,
            CancellationToken.None
        );

        AssertRequest(HttpMethod.Post, $"{WorkflowsBasePath}/workflows/{workflowId}/nudge");
        Assert.Null(_capturedBody);
    }

    [Fact]
    public async Task FailWorkflowAsync_PostsTheReasonAsJson()
    {
        var workflowId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

        using var response = await _client.FailWorkflowAsync(
            Org,
            App,
            s_environment,
            workflowId,
            "Failed by Studio user testUser from Altinn Studio",
            CancellationToken.None
        );

        AssertRequest(HttpMethod.Post, $"{WorkflowsBasePath}/workflows/{workflowId}/fail");
        Assert.Equal("application/json", _capturedRequest.Content.Headers.ContentType.MediaType);
        Assert.Equal( /*lang=json,strict*/
            """{"reason":"Failed by Studio user testUser from Altinn Studio"}""",
            _capturedBody
        );
    }

    [Fact]
    public async Task GetWorkflowFailureGroupsAsync_SendsTheWindowInUtc()
    {
        using var response = await _client.GetWorkflowFailureGroupsAsync(
            Org,
            App,
            s_environment,
            failedFrom: null,
            failedBefore: new DateTimeOffset(2026, 11, 30, 11, 0, 0, TimeSpan.FromHours(1)),
            CancellationToken.None
        );

        AssertRequest(
            HttpMethod.Get,
            $"{WorkflowsBasePath}/workflows/failures?failedBefore=2026-11-30T10%3A00%3A00.0000000%2B00%3A00"
        );
    }

    [Fact]
    public async Task ResumeFailedWorkflowsAsync_PostsTheGroupAsJson()
    {
        using var response = await _client.ResumeFailedWorkflowsAsync(
            Org,
            App,
            s_environment,
            new ResumeFailedWorkflowsRequest
            {
                StepOperationId = "ExecuteServiceTask: 2",
                StepLabels = new Dictionary<string, string> { ["stepName"] = "SendToArchive" },
                HttpStatusCode = 500,
                NormalizedMessage = "Archive answered 503 for instance */*",
                FailedBefore = new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero),
                Limit = 5,
            },
            CancellationToken.None
        );

        AssertRequest(HttpMethod.Post, $"{WorkflowsBasePath}/workflows/resume");
        Assert.Equal("application/json", _capturedRequest.Content.Headers.ContentType.MediaType);
        using var body = System.Text.Json.JsonDocument.Parse(_capturedBody);
        Assert.Equal("ExecuteServiceTask: 2", body.RootElement.GetProperty("stepOperationId").GetString());
        Assert.Equal("SendToArchive", body.RootElement.GetProperty("stepLabels").GetProperty("stepName").GetString());
        Assert.Equal(500, body.RootElement.GetProperty("httpStatusCode").GetInt32());
        Assert.Equal(5, body.RootElement.GetProperty("limit").GetInt32());
        Assert.Equal(
            "Archive answered 503 for instance */*",
            body.RootElement.GetProperty("normalizedMessage").GetString()
        );
        Assert.Equal(
            new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero),
            body.RootElement.GetProperty("failedBefore").GetDateTimeOffset()
        );
    }

    [Fact]
    public async Task WorkflowRequests_ReturnNonSuccessResponsesInsteadOfThrowing()
    {
        _messageHandlerMock.Reset();
        _messageHandlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>()
            )
            .ReturnsAsync(
                new HttpResponseMessage(HttpStatusCode.BadGateway)
                {
                    Content = new StringContent(
                        /*lang=json,strict*/
                        """{"type":"urn:altinn:studio:gateway:workflow-engine-unavailable","title":"Workflow engine unavailable","status":502,"detail":"The workflow engine could not be reached."}"""
                    ),
                }
            );

        using var response = await _client.GetWorkflowCollectionsAsync(
            Org,
            App,
            s_environment,
            keys: null,
            failures: null,
            cursor: null,
            pageSize: null,
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains(
            "urn:altinn:studio:gateway:workflow-engine-unavailable",
            await response.Content.ReadAsStringAsync()
        );
    }

    [Fact]
    public async Task WorkflowRequests_WrapEnvironmentsRegistryFailures_WithoutCallingTheGateway()
    {
        var registryFailure = new HttpRequestException("environments.json fetch failed");
        _environmentsServiceMock
            .Setup(service => service.GetAppClusterUri(Org, s_environment.Name, It.IsAny<CancellationToken>()))
            .ThrowsAsync(registryFailure);

        var exception = await Assert.ThrowsAsync<EnvironmentsRegistryUnavailableException>(() =>
            _client.NudgeWorkflowAsync(Org, App, s_environment, Guid.NewGuid(), CancellationToken.None)
        );

        Assert.Same(registryFailure, exception.InnerException);
        Assert.Null(_capturedRequest);
    }

    [Fact]
    public async Task WorkflowRequests_PropagateUnknownEnvironmentUnwrapped()
    {
        _environmentsServiceMock
            .Setup(service => service.GetAppClusterUri(Org, s_environment.Name, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException("Environment 'at23' not found."));

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            _client.NudgeWorkflowAsync(Org, App, s_environment, Guid.NewGuid(), CancellationToken.None)
        );

        Assert.Null(_capturedRequest);
    }
}
