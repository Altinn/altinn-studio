using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Altinn.App.Api.Models;
using Altinn.App.Integration.Tests.WorkflowEngine;
using Altinn.Platform.Storage.Interface.Models;
using Xunit.Abstractions;

namespace Altinn.App.Integration.Tests.TransitionWrites;

/// <summary>
/// process/next saves what its action writes together with the move to the next task, so a transition that fails
/// validation leaves nothing of it behind.
/// </summary>
[Trait("Category", "Integration")]
[Collection(WorkflowEngineTestCollection.Name)]
public sealed class ActionWriteValidationTests(ITestOutputHelper output, AppFixtureClassFixture classFixture)
    : IClassFixture<AppFixtureClassFixture>
{
    [Fact]
    public async Task ProcessNext_ActionWriteInATransitionThatFailsValidation_IsNotSaved()
    {
        await using var fixtureScope = await classFixture.Get(
            output,
            TestApps.Basic,
            scenario: "action-write-validation"
        );
        var fixture = fixtureScope.Fixture;
        string token = await fixture.Auth.GetUserToken(userId: 1337);
        using var instantiationResponse = await fixture.Instances.PostSimplified(
            token,
            new InstantiationInstance { InstanceOwner = new InstanceOwner { PartyId = "501337" } }
        );
        using var created = await instantiationResponse.Read<Instance>();
        Assert.Equal(HttpStatusCode.Created, created.Response.StatusCode);
        Instance instance = created.Data.Model ?? throw new InvalidOperationException("No instance was created.");
        Guid modelId = Guid.Parse(instance.Data.Single(d => d.DataType == "model").Id);

        Assert.Equal(HttpStatusCode.OK, await Patch(fixture, token, created, modelId, "invalid"));
        byte[] beforeRefusal = await ReadStorageBytes(fixture, token, instance, modelId);

        (HttpStatusCode refused, string refusalBody) = await ProcessNextWithWrite(fixture, token, created);

        Instance afterRefusal = await ReadInstance(fixture, token, created);
        byte[] afterRefusalBytes = await ReadStorageBytes(fixture, token, instance, modelId);
        bool formUnchanged = beforeRefusal.AsSpan().SequenceEqual(afterRefusalBytes);
        bool stampedAfterRefusal = afterRefusal.DataValues?.ContainsKey("stamped") is true;
        output.WriteLine(
            $"After the refused transition: form unchanged {formUnchanged}, stamped {stampedAfterRefusal}"
        );

        // The same action in a transition that passes validation saves what it writes.
        Assert.Equal(HttpStatusCode.OK, await Patch(fixture, token, created, modelId, "valid"));
        (HttpStatusCode accepted, _) = await ProcessNextWithWrite(fixture, token, created);
        Instance afterAcceptance = await ReadInstance(fixture, token, created);
        string storedForm = Encoding.UTF8.GetString(await ReadStorageBytes(fixture, token, instance, modelId));

        Assert.Equal(
            (HttpStatusCode.Conflict, true, true, false, HttpStatusCode.OK, "yes", true),
            (
                refused,
                refusalBody.Contains("invalid-property1", StringComparison.Ordinal),
                formUnchanged,
                stampedAfterRefusal,
                accepted,
                afterAcceptance.DataValues?.GetValueOrDefault("stamped"),
                storedForm.Contains("stamped by the action", StringComparison.Ordinal)
            )
        );
    }

    private async Task<HttpStatusCode> Patch(
        AppFixture fixture,
        string token,
        AppFixture.ReadApiResponse<Instance> created,
        Guid modelId,
        string property1
    )
    {
        using var response = await fixture.Instances.PatchFormData(
            token,
            created,
            new DataPatchRequestMultiple
            {
                Patches =
                [
                    new(
                        modelId,
                        JsonPatchOperation.ParseList(
                            $$"""[ { "op": "add", "path": "/property1", "value": "{{property1}}" } ]"""
                        )
                    ),
                ],
                IgnoredValidators = null,
            }
        );
        return response.Response.StatusCode;
    }

    private async Task<(HttpStatusCode Status, string Body)> ProcessNextWithWrite(
        AppFixture fixture,
        string token,
        AppFixture.ReadApiResponse<Instance> created
    )
    {
        using var response = await fixture.Instances.ProcessNext(token, created, new ProcessNext { Action = "write" });
        string body = await response.Response.Content.ReadAsStringAsync();
        output.WriteLine(
            $"process/next action=write: {(int)response.Response.StatusCode} {body[..Math.Min(body.Length, 500)]}"
        );
        return (response.Response.StatusCode, body);
    }

    private static async Task<Instance> ReadInstance(
        AppFixture fixture,
        string token,
        AppFixture.ReadApiResponse<Instance> created
    )
    {
        using var response = await fixture.Instances.Get(token, created);
        using var read = await response.Read<Instance>();
        Assert.Equal(HttpStatusCode.OK, read.Response.StatusCode);
        return read.Data.Model ?? throw new InvalidOperationException("No instance was read.");
    }

    // The bytes Storage holds, read from Storage itself, so that nothing in the app reshapes them.
    private static async Task<byte[]> ReadStorageBytes(AppFixture fixture, string token, Instance instance, Guid dataId)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/storage/api/v1/instances/{instance.Id}/data/{dataId}"
        );
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await fixture.GetAppClient().SendAsync(request);
        byte[] body = await response.Content.ReadAsByteArrayAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {Encoding.UTF8.GetString(body)}");
        return body;
    }
}
