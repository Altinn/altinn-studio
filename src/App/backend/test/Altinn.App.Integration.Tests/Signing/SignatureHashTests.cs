using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
/// A task that signs the form data bound to it ("sign and submit"). The data Storage holds when the process moves on is
/// the data that was signed: its SHA-256 matches the hash in the sign document. The basic app's calculation always adds
/// a row to <c>lines</c>, so the form data has row ids to remove.
/// </summary>
[Trait("Category", "Integration")]
[Collection(WorkflowEngineTestCollection.Name)]
public sealed class SignAndSubmitSignatureHashTests(ITestOutputHelper testOutput, AppFixtureClassFixture classFixture)
    : SignatureHashTestBase(testOutput),
        IClassFixture<AppFixtureClassFixture>
{
    [Fact]
    public async Task SignAndSubmit_WithARow_StoredDataMatchesTheSignedHash()
    {
        await using var fixtureScope = await classFixture.Get(Output, TestApps.Basic, scenario: "sign-and-submit");
        var fixture = fixtureScope.Fixture;
        using Run run = await Instantiate(fixture);
        await Patch(fixture, run, WithRow);

        string beforeSign = Encoding.UTF8.GetString(await ReadStorageBytes(fixture, run, run.ModelId));
        Output.WriteLine($"Stored before sign:\n{beforeSign}");
        Assert.True(HasRowId(beforeSign));

        await ProcessNext(fixture, run, "sign", HttpStatusCode.OK);

        await AssertHashes(fixture, run, expectMatch: true);
    }

    /// <summary>
    /// The user signs with their own token when they press sign: Storage attributes the sign document to them, at the
    /// time of the press, and takes nobody's word for it.
    /// </summary>
    [Fact]
    public async Task SignAndSubmit_SignDocument_IsTheUsersAtThePress()
    {
        await using var fixtureScope = await classFixture.Get(Output, TestApps.Basic, scenario: "sign-and-submit");
        var fixture = fixtureScope.Fixture;
        using Run run = await Instantiate(fixture);
        await Patch(fixture, run, WithRow);

        DateTime pressed = DateTime.UtcNow;
        await ProcessNext(fixture, run, "sign", HttpStatusCode.OK);
        DateTime answered = DateTime.UtcNow;

        Instance instance = await ReadInstance(fixture, run);
        DataElement signature = Assert.Single(instance.Data, d => d.DataType == "signatures");
        using JsonDocument signDocument = JsonDocument.Parse(
            await ReadStorageBytes(fixture, run, Guid.Parse(signature.Id))
        );
        string? signee = signDocument.RootElement.GetProperty("signeeInfo").GetProperty("userId").GetString();
        DateTime signedTime = signDocument.RootElement.GetProperty("signedTime").GetDateTime().ToUniversalTime();
        DateTime created = signature.Created.GetValueOrDefault().ToUniversalTime();
        Output.WriteLine(
            $"Pressed {pressed:O}, answered {answered:O}; signed {signedTime:O} by {signee}, created {created:O} by {signature.CreatedBy}"
        );

        // A second's slack for the clocks of the test and the container.
        bool AtThePress(DateTime time) => time >= pressed.AddSeconds(-1) && time <= answered.AddSeconds(1);
        Assert.Equal(
            ("1337", "1337", true, true),
            (signature.CreatedBy, signee, AtThePress(signedTime), AtThePress(created))
        );
    }

    /// <summary>
    /// The request validates before anything is signed, so a refused sign and submit leaves the form as the browser
    /// last saw it, and the user can fix it and submit again.
    /// </summary>
    [Fact]
    public async Task SignAndSubmit_ValidationFails_SignsNothingAndKeepsTheBrowsersCopyValid()
    {
        await using var fixtureScope = await classFixture.Get(Output, TestApps.Basic, scenario: "sign-and-submit");
        var fixture = fixtureScope.Fixture;
        using Run run = await Instantiate(fixture);
        await Patch(
            fixture,
            run,
            """
            [
                { "op": "add", "path": "/property1", "value": "invalid" },
                { "op": "add", "path": "/lines", "value": [ { "label": "first", "amount": 1 } ] }
            ]
            """
        );
        JsonObject browsersCopy = await ReadAsTheFrontendDoes(fixture, run);
        byte[] beforeSign = await ReadStorageBytes(fixture, run, run.ModelId);

        (HttpStatusCode refusal, string refusalBody) = await ProcessNextAnswer(fixture, run, "sign");

        Instance afterRefusal = await ReadInstance(fixture, run);
        int signaturesAfterRefusal = afterRefusal.Data.Count(d => d.DataType == "signatures");
        byte[] afterRefusalBytes = await ReadStorageBytes(fixture, run, run.ModelId);
        bool dataAsBeforeSign = beforeSign.AsSpan().SequenceEqual(afterRefusalBytes);
        Output.WriteLine(
            $"After the refused sign: signatures {signaturesAfterRefusal}, data as before: {dataAsBeforeSign}"
        );

        // The browser did not reload. It removes a row from what it last saw, then fixes the field.
        HttpStatusCode rowRemoval = await TryPatch(fixture, run, RowRemovalPatch(browsersCopy));
        HttpStatusCode fieldEdit = await TryPatch(
            fixture,
            run,
            """[ { "op": "test", "path": "/property1", "value": "invalid" }, { "op": "replace", "path": "/property1", "value": "fixed" } ]"""
        );
        Output.WriteLine(
            $"Browser edits after the refused sign: row removal {(int)rowRemoval}, field edit {(int)fieldEdit}"
        );

        await ProcessNext(fixture, run, "sign", HttpStatusCode.OK);
        bool hashesMatch = await HashesMatch(fixture, run);

        Assert.Equal(
            (HttpStatusCode.Conflict, true, 0, true, HttpStatusCode.OK, HttpStatusCode.OK, true),
            (
                refusal,
                refusalBody.Contains("invalid-property1", StringComparison.Ordinal),
                signaturesAfterRefusal,
                dataAsBeforeSign,
                rowRemoval,
                fieldEdit,
                hashesMatch
            )
        );
    }

    /// <summary>
    /// Validators run in the user's request, as for any other task, so one that checks who submits sees the user.
    /// </summary>
    [Fact]
    public async Task SignAndSubmit_ValidatorThatChecksTheCaller_SeesTheSubmittingUser()
    {
        await using var fixtureScope = await classFixture.Get(Output, TestApps.Basic, scenario: "sign-and-submit");
        var fixture = fixtureScope.Fixture;
        using Run run = await Instantiate(fixture);
        await Patch(fixture, run, """[ { "op": "add", "path": "/property1", "value": "signer-check" } ]""");

        string validation;
        using (
            var validateResponse = await fixture.Generic.Get(
                $"/ttd/{fixture.App}/instances/{run.Instance.Id}/validate",
                run.Token
            )
        )
        {
            validation = await validateResponse.Response.Content.ReadAsStringAsync();
        }
        Output.WriteLine($"Validation as the user: {validation}");

        (HttpStatusCode signAndSubmit, string body) = await ProcessNextAnswer(fixture, run, "sign");

        Assert.Equal(
            (false, HttpStatusCode.OK, false),
            (
                validation.Contains("caller-is-not-the-user", StringComparison.Ordinal),
                signAndSubmit,
                body.Contains("caller-is-not-the-user", StringComparison.Ordinal)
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
        await using var fixtureScope = await classFixture.Get(Output, TestApps.Basic, scenario: "sign-and-submit");
        var fixture = fixtureScope.Fixture;
        using Run run = await Instantiate(fixture);
        await Patch(fixture, run, WithRow);
        byte[] beforeSign = await ReadStorageBytes(fixture, run, run.ModelId);

        HttpStatusCode sign = await SignThroughActions(fixture, run);

        Instance afterRefusal = await ReadInstance(fixture, run);
        int signatures = afterRefusal.Data.Count(d => d.DataType == "signatures");
        byte[] afterRefusalBytes = await ReadStorageBytes(fixture, run, run.ModelId);
        bool dataUnchanged = beforeSign.AsSpan().SequenceEqual(afterRefusalBytes);
        Output.WriteLine(
            $"Sign through actions: {(int)sign}; signatures {signatures}; data unchanged: {dataUnchanged}"
        );

        Assert.Equal((HttpStatusCode.Conflict, 0, true), (sign, signatures, dataUnchanged));
    }

    /// <summary>
    /// A sign and submit on behalf of an organization the user cannot sign for is refused before it changes the form
    /// data.
    /// </summary>
    [Fact]
    public async Task SignAndSubmit_OnBehalfOfAnUnauthorizedOrganization_IsRefusedAndChangesNothing()
    {
        await using var fixtureScope = await classFixture.Get(Output, TestApps.Basic, scenario: "sign-and-submit");
        var fixture = fixtureScope.Fixture;
        using Run run = await Instantiate(fixture);
        await Patch(fixture, run, WithRow);
        byte[] beforeSign = await ReadStorageBytes(fixture, run, run.ModelId);

        HttpStatusCode signAndSubmit;
        using (
            var response = await fixture.Instances.ProcessNext(
                run.Token,
                run.Created,
                new ProcessNext { Action = "sign", ActionOnBehalfOf = "999999999" }
            )
        )
        {
            signAndSubmit = response.Response.StatusCode;
        }

        Instance afterRefusal = await ReadInstance(fixture, run);
        int signatures = afterRefusal.Data.Count(d => d.DataType == "signatures");
        byte[] afterRefusalBytes = await ReadStorageBytes(fixture, run, run.ModelId);
        bool dataUnchanged = beforeSign.AsSpan().SequenceEqual(afterRefusalBytes);
        Output.WriteLine(
            $"Sign and submit on behalf of: {(int)signAndSubmit}; signatures {signatures}; data unchanged: {dataUnchanged}"
        );

        Assert.Equal((false, 0, true), (signAndSubmit == HttpStatusCode.OK, signatures, dataUnchanged));
    }
}

[Trait("Category", "Integration")]
[Collection(WorkflowEngineTestCollection.Name)]
public sealed class SignAfterDataTaskSignatureHashTests(
    ITestOutputHelper testOutput,
    AppFixtureClassFixture classFixture
) : SignatureHashTestBase(testOutput), IClassFixture<AppFixtureClassFixture>
{
    [Fact]
    public async Task SignAfterDataTask_WithARow_StoredDataMatchesTheSignedHash()
    {
        await using var fixtureScope = await classFixture.Get(Output, TestApps.Basic, scenario: "sign-after-data-task");
        var fixture = fixtureScope.Fixture;
        using Run run = await Instantiate(fixture);
        await Patch(fixture, run, WithRow);

        await ProcessNext(fixture, run, action: null, HttpStatusCode.OK);
        string afterDataTask = Encoding.UTF8.GetString(await ReadStorageBytes(fixture, run, run.ModelId));
        Output.WriteLine($"Stored after the data task:\n{afterDataTask}");
        Assert.False(HasRowId(afterDataTask));

        await ProcessNext(fixture, run, "sign", HttpStatusCode.OK);

        await AssertHashes(fixture, run, expectMatch: true);
    }
}

public abstract class SignatureHashTestBase(ITestOutputHelper output)
{
    private protected ITestOutputHelper Output { get; } = output;

    private protected const string WithRow = """
        [
            { "op": "add", "path": "/property1", "value": "signed" },
            { "op": "add", "path": "/lines", "value": [ { "label": "first", "amount": 1 } ] }
        ]
        """;

    /// <summary>
    /// An instance created for a test: the user's token, the instantiation response for the fixture's calls, the
    /// instance, and the id of its form data.
    /// </summary>
    private protected sealed record Run(
        string Token,
        AppFixture.ReadApiResponse<Instance> Created,
        Instance Instance,
        Guid ModelId
    ) : IDisposable
    {
        public void Dispose() => Created.Dispose();
    }

    private protected static async Task<Run> Instantiate(AppFixture fixture)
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

    private protected async Task Patch(AppFixture fixture, Run run, string patch) =>
        Assert.Equal(HttpStatusCode.OK, await TryPatch(fixture, run, patch));

    private protected async Task<HttpStatusCode> TryPatch(AppFixture fixture, Run run, string patch)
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
            Output.WriteLine($"PATCH {(int)patchResponse.Response.StatusCode}: {body[..Math.Min(body.Length, 300)]}");
        }
        return patchResponse.Response.StatusCode;
    }

    private protected async Task ProcessNext(AppFixture fixture, Run run, string? action, HttpStatusCode expected) =>
        Assert.Equal(expected, await ProcessNextStatus(fixture, run, action));

    private protected async Task<HttpStatusCode> ProcessNextStatus(AppFixture fixture, Run run, string? action) =>
        (await ProcessNextAnswer(fixture, run, action)).Status;

    private protected async Task<(HttpStatusCode Status, string Body)> ProcessNextAnswer(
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
        Output.WriteLine(
            $"process/next action={action ?? "none"}: {(int)response.Response.StatusCode} {body[..Math.Min(body.Length, 500)]}"
        );
        return (response.Response.StatusCode, body);
    }

    private protected static async Task<Instance> ReadInstance(AppFixture fixture, Run run)
    {
        using var response = await fixture.Instances.Get(run.Token, run.Created);
        using var read = await response.Read<Instance>();
        Assert.Equal(HttpStatusCode.OK, read.Response.StatusCode);
        return Required(read.Data.Model, "the instance");
    }

    private protected static async Task<HttpStatusCode> SignThroughActions(AppFixture fixture, Run run)
    {
        using var signResponse = await fixture.Generic.Post(
            $"/ttd/{fixture.App}/instances/{run.Instance.Id}/actions",
            run.Token,
            JsonContent.Create(new UserActionRequest { Action = "sign" })
        );
        return signResponse.Response.StatusCode;
    }

    /// <summary>
    /// The form data as the frontend loads it: with row ids, which the read may save.
    /// </summary>
    private protected static async Task<JsonObject> ReadAsTheFrontendDoes(AppFixture fixture, Run run)
    {
        string body = await GetFromApp(
            fixture,
            run,
            $"/ttd/{fixture.App}/instances/{run.Instance.Id}/data/{run.ModelId}?includeRowId=true"
        );
        return Required(JsonNode.Parse(body), "the form data").AsObject();
    }

    /// <summary>
    /// A patch as the frontend makes it when a row is removed: a test of the whole list it last saw.
    /// </summary>
    private protected static string RowRemovalPatch(JsonObject browsersCopy) =>
        $$"""[ { "op": "test", "path": "/lines", "value": {{Required(browsersCopy["lines"], "the rows").ToJsonString()}} }, { "op": "remove", "path": "/lines/0" } ]""";

    private static async Task<string> GetFromApp(AppFixture fixture, Run run, string path)
    {
        using var response = await fixture.Generic.Get(path, run.Token);
        string body = await response.Response.Content.ReadAsStringAsync();
        Assert.True(response.Response.IsSuccessStatusCode, $"GET {path}: {(int)response.Response.StatusCode} {body}");
        return body;
    }

    /// <summary>
    /// The bytes Storage holds for the element, read from Storage itself, so that nothing in the app reshapes them.
    /// </summary>
    private protected static async Task<byte[]> ReadStorageBytes(AppFixture fixture, Run run, Guid dataElementId)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/storage/api/v1/instances/{run.Instance.Id}/data/{dataElementId}"
        );
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", run.Token);
        using var response = await fixture.GetAppClient().SendAsync(request);
        byte[] body = await response.Content.ReadAsByteArrayAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {Encoding.UTF8.GetString(body)}");
        return body;
    }

    private static T Required<T>(T? value, string what)
        where T : class => value ?? throw new InvalidOperationException($"The response has no {what}");

    /// <summary>
    /// Whether a row carries an id. The test model writes a removed id as an empty GUID, where generated models leave
    /// the attribute out.
    /// </summary>
    private protected static bool HasRowId(string xml) =>
        Regex.Matches(xml, "altinnRowId=\"([^\"]+)\"").Any(match => match.Groups[1].Value != Guid.Empty.ToString());

    private protected async Task AssertHashes(AppFixture fixture, Run run, bool expectMatch) =>
        Assert.Equal(expectMatch, await HashesMatch(fixture, run));

    private protected async Task<bool> HashesMatch(AppFixture fixture, Run run)
    {
        Instance instance = await ReadInstance(fixture, run);
        DataElement signature = Assert.Single(instance.Data, d => d.DataType == "signatures");
        using JsonDocument signDocument = JsonDocument.Parse(
            await ReadStorageBytes(fixture, run, Guid.Parse(signature.Id))
        );
        JsonElement elementSignature = Assert.Single(
            signDocument.RootElement.GetProperty("dataElementSignatures").EnumerateArray()
        );
        Assert.Equal(run.ModelId.ToString(), elementSignature.GetProperty("dataElementId").GetString());
        string signedHash = Required(elementSignature.GetProperty("sha256Hash").GetString(), "signed hash");

        byte[] stored = await ReadStorageBytes(fixture, run, run.ModelId);
        string storedHash = Convert.ToHexString(SHA256.HashData(stored)).ToLowerInvariant();
        DataElement model = instance.Data.Single(d => d.Id == run.ModelId.ToString());

        Output.WriteLine($"Process: task {instance.Process.CurrentTask?.ElementId ?? "(ended)"}");
        Output.WriteLine($"Signed at {signature.Created:O}, model last changed {model.LastChanged:O}");
        Output.WriteLine($"Signed hash {signedHash}\nStored hash {storedHash}");
        Output.WriteLine($"Stored now:\n{Encoding.UTF8.GetString(stored)}");

        return signedHash == storedHash;
    }
}
