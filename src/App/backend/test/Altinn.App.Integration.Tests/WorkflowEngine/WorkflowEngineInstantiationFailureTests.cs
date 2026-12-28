using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Altinn.App.Api.Models;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit.Abstractions;

namespace Altinn.App.Integration.Tests.WorkflowEngine;

[Trait("Category", "Integration")]
[Collection(WorkflowEngineTestCollection.Name)]
public class WorkflowEngineInstantiationFailureTests(ITestOutputHelper output, AppFixtureClassFixture classFixture)
    : IClassFixture<AppFixtureClassFixture>
{
    [Fact]
    public async Task PostSimplified_WhenInitialWorkflowCommandFails_DeletesTheInstance()
    {
        await using var fixtureScope = await classFixture.Get(
            output,
            TestApps.Basic,
            scenario: "workflow-engine-instantiation-failure"
        );
        var fixture = fixtureScope.Fixture;

        string token = await fixture.Auth.GetUserToken(userId: 1337);

        using var instantiationResponse = await fixture.Instances.PostSimplified(
            token,
            new InstantiationInstance { InstanceOwner = new InstanceOwner { PartyId = "501337" } }
        );
        using var readProblem = await instantiationResponse.Read<ProblemDetails>();

        Assert.Equal(HttpStatusCode.InternalServerError, readProblem.Response.StatusCode);

        Assert.NotNull(readProblem.Data.Body);
        using JsonDocument document = JsonDocument.Parse(readProblem.Data.Body);
        JsonElement root = document.RootElement;

        Assert.Equal("Instance initialization failed.", root.GetProperty("title").GetString());
        Assert.Equal(StatusCodes.Status500InternalServerError, root.GetProperty("status").GetInt32());
        Assert.Contains("Runtime deleted the instance", root.GetProperty("detail").GetString());
        Assert.Equal("workflowFailed", root.GetProperty("initializationState").GetString());
        Assert.True(root.GetProperty("workflowAccepted").GetBoolean());
        Assert.True(root.GetProperty("instanceDeleted").GetBoolean());
        Assert.Equal("retryInstanceCreation", root.GetProperty("recommendedAction").GetString());
        Assert.False(root.TryGetProperty("resumeEndpoint", out _));

        JsonElement workflowFailure = root.GetProperty("workflowFailure");
        Assert.Equal("stepFailed", workflowFailure.GetProperty("kind").GetString());
        Assert.Equal("OnTaskStartingHook", workflowFailure.GetProperty("stepOperationId").GetString());
        Assert.Contains(
            "FailingTaskStartHandler: Scenario task start failed permanently.",
            workflowFailure.GetProperty("lastError").GetProperty("message").GetString()
        );

        string? instanceId = root.GetProperty("instanceId").GetString();
        Assert.NotNull(instanceId);
        int instanceOwnerPartyId = root.GetProperty("instanceOwnerPartyId").GetInt32();
        Guid instanceGuid = root.GetProperty("instanceGuid").GetGuid();
        Assert.Equal($"501337/{instanceGuid}", instanceId);

        using var getRequest = new HttpRequestMessage(
            HttpMethod.Get,
            $"/ttd/{fixture.EffectiveApp}/instances/{instanceOwnerPartyId}/{instanceGuid}"
        );
        getRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var getResponse = await fixture.GetAppClient().SendAsync(getRequest);
        using var readInstance = await new AppFixture.ApiResponse(fixture, getResponse).Read<Instance>();

        Assert.Equal(HttpStatusCode.OK, readInstance.Response.StatusCode);
        Instance? deleted = readInstance.Data.Model;
        Assert.NotNull(deleted);
        Assert.True(deleted.Status?.IsHardDeleted);
    }

    [Fact]
    public async Task PostSimplified_WhenTheCallerMayNotDeleteTheInstance_KeepsItHeldAndPointsToResume()
    {
        await using var fixtureScope = await classFixture.Get(
            output,
            TestApps.Basic,
            scenario: "workflow-engine-instantiation-failure"
        );
        var fixture = fixtureScope.Fixture;

        // The app's policy lets the service owner create an instance, but not delete one.
        string token = await fixture.Auth.GetServiceOwnerToken();

        using var instantiationResponse = await fixture.Instances.PostSimplified(
            token,
            new InstantiationInstance { InstanceOwner = new InstanceOwner { PartyId = "501337" } }
        );
        using var readProblem = await instantiationResponse.Read<ProblemDetails>();

        Assert.Equal(HttpStatusCode.InternalServerError, readProblem.Response.StatusCode);

        Assert.NotNull(readProblem.Data.Body);
        using JsonDocument document = JsonDocument.Parse(readProblem.Data.Body);
        JsonElement root = document.RootElement;

        Assert.Equal("workflowFailed", root.GetProperty("initializationState").GetString());
        Assert.False(root.TryGetProperty("instanceDeleted", out _));
        Assert.Equal("resumeCurrentTask", root.GetProperty("recommendedAction").GetString());
        Assert.True(root.TryGetProperty("resumeEndpoint", out _));

        int instanceOwnerPartyId = root.GetProperty("instanceOwnerPartyId").GetInt32();
        Guid instanceGuid = root.GetProperty("instanceGuid").GetGuid();
        using var getRequest = new HttpRequestMessage(
            HttpMethod.Get,
            $"/ttd/{fixture.EffectiveApp}/instances/{instanceOwnerPartyId}/{instanceGuid}"
        );
        getRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var getResponse = await fixture.GetAppClient().SendAsync(getRequest);
        using var readInstance = await new AppFixture.ApiResponse(fixture, getResponse).Read<Instance>();

        Assert.Equal(HttpStatusCode.OK, readInstance.Response.StatusCode);
        Instance? kept = readInstance.Data.Model;
        Assert.NotNull(kept);
        Assert.NotEqual(true, kept.Status?.IsHardDeleted);
        Assert.Equal(ProcessStatus.Processing, kept.Process.Status);
    }
}
