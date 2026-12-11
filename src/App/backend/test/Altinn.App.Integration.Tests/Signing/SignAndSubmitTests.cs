using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Altinn.App.Api.Models;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Models.Process;
using Altinn.App.Integration.Tests.WorkflowEngine;
using Altinn.Platform.Storage.Interface.Models;
using Xunit.Abstractions;

namespace Altinn.App.Integration.Tests.Signing;

/// <summary>
/// A task that signs the form data bound to it ("sign and submit"). The data Storage archives is the data that was
/// signed: its SHA-256 matches the hash in the sign document. The scenario's layout hides <c>property2</c> when
/// <c>property3</c> is "hide-property2", and a row of <c>lines</c> whose label is "hidden".
/// </summary>
[Trait("Category", "Integration")]
[Collection(WorkflowEngineTestCollection.Name)]
public sealed class SignAndSubmitTests(ITestOutputHelper output, AppFixtureClassFixture classFixture)
    : IClassFixture<AppFixtureClassFixture>
{
    private const string Scenario = "sign-and-submit";

    private const string WithRowsAndHiddenData = """
        [
            { "op": "add", "path": "/property1", "value": "signed" },
            { "op": "add", "path": "/property2", "value": "secret" },
            { "op": "add", "path": "/property3", "value": "hide-property2" },
            { "op": "add", "path": "/lines", "value": [ { "label": "kept", "amount": 1 }, { "label": "hidden", "amount": 2 } ] }
        ]
        """;

    [Fact]
    public async Task SignAndSubmit_WithRowsAndHiddenData_StoredDataMatchesTheSignedHash()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, Scenario);
        var fixture = fixtureScope.Fixture;
        using Run run = await Instantiate(fixture);
        await Patch(fixture, run, WithRowsAndHiddenData);

        string beforeSign = Encoding.UTF8.GetString(await ReadStorageBytes(fixture, run, run.ModelId));
        output.WriteLine($"Stored before sign:\n{beforeSign}");
        Assert.Equal((true, true, 2), (HasRowId(beforeSign), beforeSign.Contains("secret"), CountRows(beforeSign)));

        await ProcessNext(fixture, run, "sign", HttpStatusCode.OK);

        Instance instance = await ReadInstance(fixture, run);
        string stored = Encoding.UTF8.GetString(await ReadStorageBytes(fixture, run, run.ModelId));
        Assert.Equal(
            (true, true, false, false, 1, true),
            (
                instance.Process.Ended.HasValue,
                await HashesMatch(fixture, run),
                HasRowId(stored),
                stored.Contains("secret"),
                CountRows(stored),
                stored.Contains("<label>kept</label>")
            )
        );
    }

    /// <summary>
    /// The sign comes before validation, so a refused sign and submit leaves a sign document and cleaned data in
    /// Storage. Signing again replaces the signee's sign document, and the archived data matches it.
    /// </summary>
    [Fact]
    public async Task SignAndSubmit_ValidationFailsThenRetry_StoredDataMatchesTheSignedHash()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, Scenario);
        var fixture = fixtureScope.Fixture;
        using Run run = await Instantiate(fixture);
        await Patch(fixture, run, WithRowsAndHiddenData);
        await Patch(fixture, run, """[ { "op": "replace", "path": "/property1", "value": "invalid" } ]""");

        (HttpStatusCode refusal, string refusalBody) = await ProcessNextAnswer(fixture, run, "sign");

        Instance afterRefusal = await ReadInstance(fixture, run);
        string afterRefusalData = Encoding.UTF8.GetString(await ReadStorageBytes(fixture, run, run.ModelId));
        HttpStatusCode fix = await TryPatch(
            fixture,
            run,
            """[ { "op": "test", "path": "/property1", "value": "invalid" }, { "op": "replace", "path": "/property1", "value": "fixed" } ]"""
        );

        (HttpStatusCode retry, _) = await ProcessNextAnswer(fixture, run, "sign");

        Instance afterRetry = await ReadInstance(fixture, run);
        Assert.Equal(
            (HttpStatusCode.Conflict, true, 1, false, 1, HttpStatusCode.OK, HttpStatusCode.OK, true, 1, true),
            (
                refusal,
                refusalBody.Contains("invalid-property1", StringComparison.Ordinal),
                afterRefusal.Data.Count(d => d.DataType == "signatures"),
                HasRowId(afterRefusalData),
                CountRows(afterRefusalData),
                fix,
                retry,
                afterRetry.Process.Ended.HasValue,
                afterRetry.Data.Count(d => d.DataType == "signatures"),
                await HashesMatch(fixture, run)
            )
        );
    }

    /// <summary>
    /// A task that signs its own form data is signed by submitting it. A sign through the signing panel's endpoint is
    /// refused, and changes nothing.
    /// </summary>
    [Fact]
    public async Task SignAndSubmit_SignThroughActions_IsRefusedAndChangesNothing()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, Scenario);
        var fixture = fixtureScope.Fixture;
        using Run run = await Instantiate(fixture);
        await Patch(fixture, run, WithRowsAndHiddenData);
        byte[] beforeSign = await ReadStorageBytes(fixture, run, run.ModelId);

        (HttpStatusCode sign, string body) = await SignThroughActions(fixture, run);

        Instance afterRefusal = await ReadInstance(fixture, run);
        byte[] afterRefusalBytes = await ReadStorageBytes(fixture, run, run.ModelId);
        Assert.Equal(
            (HttpStatusCode.Conflict, true, 0, true),
            (
                sign,
                body.Contains("SignBySubmitting", StringComparison.Ordinal),
                afterRefusal.Data.Count(d => d.DataType == "signatures"),
                beforeSign.AsSpan().SequenceEqual(afterRefusalBytes)
            )
        );
    }

    /// <summary>
    /// A refused sign and submit has already removed the hidden row in Storage, so its validation issues index the rows
    /// as Storage now holds them.
    /// </summary>
    [Fact]
    public async Task SignAndSubmit_ValidationFails_IssuesIndexTheRowsAsStorageHoldsThem()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, Scenario);
        var fixture = fixtureScope.Fixture;
        using Run run = await Instantiate(fixture);
        await Patch(
            fixture,
            run,
            """
            [
                { "op": "add", "path": "/property1", "value": "signed" },
                { "op": "add", "path": "/lines", "value": [
                    { "label": "hidden", "amount": 1 },
                    { "label": "b", "amount": -1 },
                    { "label": "c", "amount": -1 }
                ] }
            ]
            """
        );

        (HttpStatusCode refusal, string refusalBody) = await ProcessNextAnswer(fixture, run, "sign");

        IEnumerable<(string? Field, string? Description)> issues = Required(
                JsonNode.Parse(refusalBody)?["validationIssues"],
                "validation issues"
            )
            .AsArray()
            .Where(issue => issue?["code"]?.GetValue<string>() == "negative-amount")
            .Select(issue => (issue?["field"]?.GetValue<string>(), issue?["description"]?.GetValue<string>()));
        string stored = Encoding.UTF8.GetString(await ReadStorageBytes(fixture, run, run.ModelId));
        Assert.Equal(
            (
                HttpStatusCode.Conflict,
                "(lines[0].amount, The row b has a negative amount); (lines[1].amount, The row c has a negative amount)",
                "b; c"
            ),
            (
                refusal,
                string.Join("; ", issues),
                string.Join(
                    "; ",
                    Regex.Matches(stored, "<label>([^<]*)</label>").Select(label => label.Groups[1].Value)
                )
            )
        );
    }

    /// <summary>
    /// An instance created for a test: the user's token, the instantiation response for the fixture's calls, the
    /// instance, and the id of its form data.
    /// </summary>
    private sealed record Run(
        string Token,
        AppFixture.ReadApiResponse<Instance> Created,
        Instance Instance,
        Guid ModelId
    ) : IDisposable
    {
        public void Dispose() => Created.Dispose();
    }

    private static async Task<Run> Instantiate(AppFixture fixture)
    {
        string token = await fixture.Auth.GetUserToken(userId: 1337);
        using var instantiationResponse = await fixture.Instances.PostSimplified(
            token,
            new InstantiationInstance { InstanceOwner = new InstanceOwner { PartyId = "501337" } }
        );
        var created = await instantiationResponse.Read<Instance>();
        Assert.Equal(HttpStatusCode.Created, created.Response.StatusCode);
        Instance instance = Required(created.Data.Model, "the created instance");
        Guid modelId = Guid.Parse(instance.Data.Single(d => d.DataType == "model").Id);
        return new Run(token, created, instance, modelId);
    }

    private async Task Patch(AppFixture fixture, Run run, string patch) =>
        Assert.Equal(HttpStatusCode.OK, await TryPatch(fixture, run, patch));

    private async Task<HttpStatusCode> TryPatch(AppFixture fixture, Run run, string patch)
    {
        using var patchResponse = await fixture.Instances.PatchFormData(
            run.Token,
            run.Created,
            new DataPatchRequestMultiple
            {
                Patches = [new(run.ModelId, JsonPatchOperation.ParseList(patch))],
                IgnoredValidators = null,
            }
        );
        if (!patchResponse.Response.IsSuccessStatusCode)
        {
            string body = await patchResponse.Response.Content.ReadAsStringAsync();
            output.WriteLine($"PATCH {(int)patchResponse.Response.StatusCode}: {body[..Math.Min(body.Length, 300)]}");
        }
        return patchResponse.Response.StatusCode;
    }

    private async Task ProcessNext(AppFixture fixture, Run run, string? action, HttpStatusCode expected) =>
        Assert.Equal(expected, (await ProcessNextAnswer(fixture, run, action)).Status);

    private async Task<(HttpStatusCode Status, string Body)> ProcessNextAnswer(
        AppFixture fixture,
        Run run,
        string? action
    )
    {
        using var response = await fixture.Instances.ProcessNext(
            run.Token,
            run.Created,
            action is null ? null : new ProcessNext { Action = action }
        );
        string body = await response.Response.Content.ReadAsStringAsync();
        output.WriteLine(
            $"process/next action={action ?? "none"}: {(int)response.Response.StatusCode} {body[..Math.Min(body.Length, 2000)]}"
        );
        return (response.Response.StatusCode, body);
    }

    private async Task<(HttpStatusCode Status, string Body)> SignThroughActions(AppFixture fixture, Run run)
    {
        using var signResponse = await fixture.Generic.Post(
            $"/ttd/{fixture.App}/instances/{run.Instance.Id}/actions",
            run.Token,
            JsonContent.Create(new UserActionRequest { Action = "sign" })
        );
        string body = await signResponse.Response.Content.ReadAsStringAsync();
        output.WriteLine($"actions sign: {(int)signResponse.Response.StatusCode} {body[..Math.Min(body.Length, 500)]}");
        return (signResponse.Response.StatusCode, body);
    }

    private static Task<Instance> ReadInstance(AppFixture fixture, Run run) =>
        SignatureHashes.ReadInstance(fixture, run.Created);

    private static Task<byte[]> ReadStorageBytes(AppFixture fixture, Run run, Guid dataElementId) =>
        SignatureHashes.ReadStorageBytes(fixture, run.Instance.Id, dataElementId, run.Token);

    private Task<bool> HashesMatch(AppFixture fixture, Run run) =>
        SignatureHashes.StoredDataMatchesSignature(fixture, run.Created, run.ModelId, output);

    private static T Required<T>(T? value, string what)
        where T : class => value ?? throw new InvalidOperationException($"The response has no {what}");

    /// <summary>
    /// Whether a row carries an id. The test model writes a removed id as an empty GUID, where generated models leave
    /// the attribute out.
    /// </summary>
    private static bool HasRowId(string xml) =>
        Regex.Matches(xml, "altinnRowId=\"([^\"]+)\"").Any(match => match.Groups[1].Value != Guid.Empty.ToString());

    private static int CountRows(string xml) => Regex.Matches(xml, "<lines[ >]").Count;
}
