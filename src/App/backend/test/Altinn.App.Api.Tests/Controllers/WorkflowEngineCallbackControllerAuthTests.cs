using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Altinn.App.Api.Tests.Data;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Tests.Common.Auth;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

public class WorkflowEngineCallbackControllerAuthTests : ApiTestBase
{
    private const string Org = "tdd";
    private const string App = "contributer-restriction";
    private const int InstanceOwnerPartyId = 500600;
    private const string SomeCommand = "some-command";

    public WorkflowEngineCallbackControllerAuthTests(ITestOutputHelper outputHelper)
        : base(outputHelper) { }

    private static StringContent EmptyPayload() => new("{}", Encoding.UTF8, "application/json");

    private string GenerateToken(Guid instanceGuid) =>
        Services.GenerateCallbackToken(instanceGuid, commandKeys: [SomeCommand, CommitProcessState.Key]);

    /// <summary>
    /// Produces a properly HMAC-signed state envelope around the given inner state, as the app would at enqueue
    /// time. The callback controller verifies this signature before trusting any of the blob.
    /// </summary>
    private string SignState(WorkflowCallbackState state) =>
        Services
            .GetRequiredService<WorkflowStateSigner>()
            .Sign(JsonSerializer.Serialize(state), SigningDomain.CallbackState);

    private static string CallbackUrl(Guid instanceGuid) =>
        $"{Org}/{App}/instances/{InstanceOwnerPartyId}/{instanceGuid}/workflow-engine-callbacks/{SomeCommand}";

    /// <summary>
    /// Asserts that state restoration is what rejected the callback. The controller has several non-retryable
    /// 422 branches, so the status code alone does not pin down which one a test exercised.
    /// </summary>
    private static async Task AssertStateRestorationRejected(HttpResponseMessage response)
    {
        ProblemDetails? problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal("Invalid State", problem?.Title);
    }

    [Fact]
    public async Task Callback_WithoutToken_ReturnsUnauthorized()
    {
        using var client = GetRootedClient(Org, App);
        using var content = EmptyPayload();

        using var response = await client.PostAsync(CallbackUrl(Guid.NewGuid()), content);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Callback_WithValidTokenForInstance_PassesAuthentication()
    {
        var instanceGuid = Guid.NewGuid();
        using var client = GetRootedClient(Org, App);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            GenerateToken(instanceGuid)
        );
        using var content = EmptyPayload();

        using var response = await client.PostAsync(CallbackUrl(instanceGuid), content);

        // Auth passed; the request may still fail later (e.g. unknown command / invalid body), but not with 401.
        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Callback_WithTokenForDifferentInstance_ReturnsUnauthorized()
    {
        using var client = GetRootedClient(Org, App);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            GenerateToken(Guid.NewGuid())
        );
        using var content = EmptyPayload();

        // Token's jti is bound to a different instance than the one in the route.
        using var response = await client.PostAsync(CallbackUrl(Guid.NewGuid()), content);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Callback_ForCommandTheTokenDoesNotCover_ReturnsUnauthorized()
    {
        var instanceGuid = Guid.NewGuid();
        using var client = GetRootedClient(Org, App);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Services.GenerateCallbackToken(instanceGuid, commandKeys: [CommitProcessState.Key])
        );
        using var content = EmptyPayload();

        // Same instance, same signing code: only the command in the route is outside what the token was minted for.
        using var response = await client.PostAsync(CallbackUrl(instanceGuid), content);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Callback_WithActorOtherThanTheTokens_IsRejectedBeforeAnyCommandRuns(bool actorMatches)
    {
        var instanceGuid = Guid.NewGuid();
        var mintedFor = new Actor { UserId = 1337, Language = "nb" };
        var claimed = actorMatches ? mintedFor with { Language = "en" } : mintedFor with { UserId = 1338 };

        using var client = GetRootedClient(Org, App);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Services.GenerateCallbackToken(instanceGuid, mintedFor, CommitProcessState.Key)
        );
        var payload = new AppCallbackPayload
        {
            CommandKey = CommitProcessState.Key,
            Actor = claimed,
            WorkflowId = Guid.NewGuid(),
            StepId = Guid.NewGuid(),
            ExecutionReferenceTime = DateTimeOffset.UnixEpoch,
            State = "not-a-signed-envelope",
        };
        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(
            $"{Org}/{App}/instances/{InstanceOwnerPartyId}/{instanceGuid}/workflow-engine-callbacks/{CommitProcessState.Key}",
            content
        );

        // Either way the request is a non-retryable 422; the title says which check stopped it. A matching actor
        // (language aside) gets past the actor check and is stopped by the unsigned state instead.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        ProblemDetails? problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal(actorMatches ? "Invalid State" : "Actor Mismatch", problem?.Title);
    }

    [Fact]
    public async Task Callback_WithStateForDifferentInstance_IsRejected()
    {
        // The token authenticates for the route instance, but the state blob targets a DIFFERENT instance.
        // RestoreState rejects this mispairing so a callback can't drive the wrong instance's state. It's a
        // deterministic engine/app invariant violation, so the controller returns a non-retryable 422 (not 403:
        // the caller is authenticated and authorized; the engine-stored state is what's wrong).
        var routeInstanceGuid = Guid.NewGuid();
        var otherInstanceGuid = Guid.NewGuid();

        using var client = GetRootedClient(Org, App);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            GenerateToken(routeInstanceGuid)
        );

        var stateInstance = new Instance
        {
            Id = $"{InstanceOwnerPartyId}/{otherInstanceGuid}",
            AppId = $"{Org}/{App}",
            Org = Org,
            InstanceOwner = new InstanceOwner { PartyId = InstanceOwnerPartyId.ToString() },
            Data = [],
        };
        var payload = new AppCallbackPayload
        {
            CommandKey = CommitProcessState.Key,
            Actor = new Actor { Language = "nb" },
            WorkflowId = Guid.NewGuid(),
            StepId = Guid.NewGuid(),
            ExecutionReferenceTime = DateTimeOffset.UnixEpoch,
            // Properly signed so the instance-mismatch check (not the signature check) is what rejects it.
            State = SignState(
                new WorkflowCallbackState
                {
                    Instance = stateInstance,
                    InstanceVersion = 1,
                    ProcessStateVersion = 1,
                    FormData = [],
                }
            ),
        };
        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(
            $"{Org}/{App}/instances/{InstanceOwnerPartyId}/{routeInstanceGuid}/workflow-engine-callbacks/{CommitProcessState.Key}",
            content
        );

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Callback_WithUnsignedStateBlob_IsRejected()
    {
        // A leaked callback token combined with a hand-crafted (unsigned) state blob must not be honored:
        // the HMAC envelope is missing, so verification fails and the controller returns a non-retryable 422.
        var routeInstanceGuid = Guid.NewGuid();

        using var client = GetRootedClient(Org, App);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            GenerateToken(routeInstanceGuid)
        );

        var stateInstance = new Instance
        {
            Id = $"{InstanceOwnerPartyId}/{routeInstanceGuid}",
            AppId = $"{Org}/{App}",
            Org = Org,
            InstanceOwner = new InstanceOwner { PartyId = InstanceOwnerPartyId.ToString() },
            Data = [],
        };
        var payload = new AppCallbackPayload
        {
            CommandKey = CommitProcessState.Key,
            Actor = new Actor { Language = "nb" },
            WorkflowId = Guid.NewGuid(),
            StepId = Guid.NewGuid(),
            ExecutionReferenceTime = DateTimeOffset.UnixEpoch,
            // Raw inner state, NOT wrapped in a signed envelope.
            State = JsonSerializer.Serialize(
                new WorkflowCallbackState
                {
                    Instance = stateInstance,
                    InstanceVersion = 1,
                    ProcessStateVersion = 1,
                    FormData = [],
                }
            ),
        };
        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(
            $"{Org}/{App}/instances/{InstanceOwnerPartyId}/{routeInstanceGuid}/workflow-engine-callbacks/{CommitProcessState.Key}",
            content
        );

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        await AssertStateRestorationRejected(response);
    }

    [Fact]
    public async Task Callback_WithTamperedSignedStateBlob_IsRejected()
    {
        // Take a validly signed envelope, then mutate the signed payload bytes. The detached HMAC no longer
        // matches, so the controller rejects it with a non-retryable 422.
        var routeInstanceGuid = Guid.NewGuid();

        using var client = GetRootedClient(Org, App);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            GenerateToken(routeInstanceGuid)
        );

        var stateInstance = new Instance
        {
            Id = $"{InstanceOwnerPartyId}/{routeInstanceGuid}",
            AppId = $"{Org}/{App}",
            Org = Org,
            InstanceOwner = new InstanceOwner { PartyId = InstanceOwnerPartyId.ToString() },
            Data = [],
        };
        string signed = SignState(
            new WorkflowCallbackState
            {
                Instance = stateInstance,
                InstanceVersion = 1,
                ProcessStateVersion = 1,
                FormData = [],
            }
        );
        var envelope = JsonSerializer.Deserialize<SignedWorkflowState>(signed)!;
        string tampered = JsonSerializer.Serialize(
            envelope with
            {
                // Mutate the signed payload bytes; the detached HMAC will no longer match.
                Payload = envelope.Payload.Replace(Org, "evil"),
            }
        );

        var payload = new AppCallbackPayload
        {
            CommandKey = CommitProcessState.Key,
            Actor = new Actor { Language = "nb" },
            WorkflowId = Guid.NewGuid(),
            StepId = Guid.NewGuid(),
            ExecutionReferenceTime = DateTimeOffset.UnixEpoch,
            State = tampered,
        };
        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(
            $"{Org}/{App}/instances/{InstanceOwnerPartyId}/{routeInstanceGuid}/workflow-engine-callbacks/{CommitProcessState.Key}",
            content
        );

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        await AssertStateRestorationRejected(response);
    }

    [Theory]
    [InlineData("tampered")]
    [InlineData("another-instance")]
    [InlineData("another-command")]
    public async Task Callback_WithEncryptedPayloadThatCannotBeDecrypted_IsRejected(string scenario)
    {
        var instanceGuid = Guid.NewGuid();
        using var client = GetRootedClient(Org, App);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            GenerateToken(instanceGuid)
        );
        string encrypted = Services
            .GetRequiredService<WorkflowDataEncryptor>()
            .Encrypt(
                """{"$type":"processStateChange"}""",
                WorkflowDataKind.CommandPayload,
                WorkflowDataEncryptor.CommandPayloadBinding(
                    scenario == "another-instance" ? Guid.NewGuid() : instanceGuid,
                    scenario == "another-command" ? ReleaseProcessingStatus.Key : CommitProcessState.Key
                )
            );
        var payload = new AppCallbackPayload
        {
            CommandKey = CommitProcessState.Key,
            Actor = new Actor { Language = "nb" },
            WorkflowId = Guid.NewGuid(),
            StepId = Guid.NewGuid(),
            ExecutionReferenceTime = DateTimeOffset.UnixEpoch,
            Payload = scenario == "tampered" ? encrypted[..^4] + (encrypted[^4] == 'A' ? "BBBB" : "AAAA") : encrypted,
            State = "not-a-signed-envelope",
        };
        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(
            $"{Org}/{App}/instances/{InstanceOwnerPartyId}/{instanceGuid}/workflow-engine-callbacks/{CommitProcessState.Key}",
            content
        );

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        ProblemDetails? problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal("Invalid Payload", problem?.Title);
    }

    [Fact]
    public async Task Callback_WithUserToken_ReturnsUnauthorized()
    {
        // A regular end-user JwtCookie token must not be accepted on a callback endpoint: the selector
        // routes callback paths to the callback handler, which only honors workflow callback tokens.
        using var client = GetRootedClient(Org, App);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TestAuthentication.GetUserToken(userId: 1337, partyId: InstanceOwnerPartyId)
        );
        using var content = EmptyPayload();

        using var response = await client.PostAsync(CallbackUrl(Guid.NewGuid()), content);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // --- Selector fall-through: non-callback requests must still flow through JwtCookie exactly as before. ---

    [Fact]
    public async Task NonCallbackRequest_WithValidUserToken_StillAuthenticatesViaJwtCookie()
    {
        // The selector must forward non-callback requests to JwtCookie unchanged: a valid user token still
        // authenticates the regular (old) execution path. Use the same plain [Authorize] endpoint as the
        // negative test below so the assertion isolates authentication (not instance retrieval/authorization).
        using var client = GetRootedClient(Org, App);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TestAuthentication.GetUserToken(userId: 1337, partyId: InstanceOwnerPartyId)
        );

        using var response = await client.GetAsync($"{Org}/{App}/api/v1/profile/user");

        // Auth passed via JwtCookie; specifically NOT the 401 we'd get if the selector mis-routed or the token
        // were rejected.
        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task NonCallbackRequest_WithCallbackToken_IsNotAuthenticated()
    {
        // A workflow callback token must not grant access to non-callback endpoints: the selector routes
        // these to JwtCookie, which cannot validate the HMAC callback token, so authentication fails.
        // Use a plain [Authorize] endpoint (no resource policy) so the assertion isolates authentication.
        using var client = GetRootedClient(Org, App);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            GenerateToken(Guid.NewGuid())
        );

        using var response = await client.GetAsync($"{Org}/{App}/api/v1/profile/user");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
