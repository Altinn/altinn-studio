using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Altinn.App.Api.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Mvc;
using Xunit.Abstractions;

namespace Altinn.App.Integration.Tests.WorkflowEngine;

[Trait("Category", "Integration")]
[Collection(WorkflowEngineTestCollection.Name)]
public class WorkflowEngineInstantiationHangingHookTests(ITestOutputHelper output, AppFixtureClassFixture classFixture)
    : IClassFixture<AppFixtureClassFixture>
{
    [Fact]
    public async Task PostSimplified_WhenATaskStartHookHangs_FailsTheWorkflowAndDeletesTheInstance()
    {
        await using var fixtureScope = await classFixture.Get(
            output,
            TestApps.Basic,
            scenario: "workflow-engine-instantiation-hanging-hook"
        );
        var fixture = fixtureScope.Fixture;

        string token = await fixture.Auth.GetUserToken(userId: 1337);

        var stopwatch = Stopwatch.StartNew();
        using var instantiationResponse = await fixture.Instances.PostSimplified(
            token,
            new InstantiationInstance { InstanceOwner = new InstanceOwner { PartyId = "501337" } }
        );
        stopwatch.Stop();
        using var readProblem = await instantiationResponse.Read<ProblemDetails>();

        // Each attempt of the hook is cut off after 20 seconds, and the step is not retried past 30 seconds.
        Assert.Equal(HttpStatusCode.InternalServerError, readProblem.Response.StatusCode);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(90), $"Instantiation answered after {stopwatch.Elapsed}");

        Assert.NotNull(readProblem.Data.Body);
        using JsonDocument document = JsonDocument.Parse(readProblem.Data.Body);
        JsonElement root = document.RootElement;

        Assert.Equal("workflowFailed", root.GetProperty("initializationState").GetString());
        Assert.Equal("retryInstanceCreation", root.GetProperty("recommendedAction").GetString());
        Assert.True(root.GetProperty("instanceDeleted").GetBoolean());
        Assert.False(root.TryGetProperty("resumeEndpoint", out _));

        JsonElement workflowFailure = root.GetProperty("workflowFailure");
        Assert.Equal("stepFailed", workflowFailure.GetProperty("kind").GetString());
        Assert.Equal("OnTaskStartingHook", workflowFailure.GetProperty("stepOperationId").GetString());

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
        Instance? deleted = readInstance.Data.Model;
        Assert.NotNull(deleted);
        Assert.True(deleted.Status?.IsHardDeleted);
    }
}
