using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Altinn.App.Api.Models;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Integration.Tests.ProcessFlow;

/// <summary>A response read to the end, so a test can assert on it without holding the HTTP response open.</summary>
internal sealed record ApiResult<T>(HttpStatusCode Status, T? Model, string? Body)
{
    public T Ok()
    {
        Assert.True(Status is HttpStatusCode.OK or HttpStatusCode.Created, $"Expected success, got {Status}: {Body}");
        return Model ?? throw new InvalidOperationException($"No body for {Status}: {Body}");
    }

    public JsonElement Problem(HttpStatusCode expected)
    {
        Assert.True(Status == expected, $"Expected {expected}, got {Status}: {Body}");
        return JsonDocument.Parse(Body!).RootElement.Clone();
    }
}

/// <summary>One user's instance of the basic app, driven through the app's public API.</summary>
internal sealed class InstanceSession : IDisposable
{
    public const int UserId = 1337;
    public const string PartyId = "501337";

    private static readonly JsonSerializerOptions _webOptions = new(JsonSerializerDefaults.Web);

    private readonly AppFixture.ReadApiResponse<Instance> _created;

    private InstanceSession(AppFixture fixture, string token, AppFixture.ReadApiResponse<Instance> created)
    {
        Fixture = fixture;
        Token = token;
        _created = created;
    }

    public AppFixture Fixture { get; }
    public string Token { get; }
    public Instance Created => _created.Data.Model!;
    public string InstancePath => $"/ttd/basic/instances/{Created.Id}";
    public string ModelElementId => Created.Data.Single(d => d.DataType == "model").Id;

    public static async Task<InstanceSession> Start(AppFixture fixture)
    {
        string token = await fixture.Auth.GetUserToken(userId: UserId);
        using var response = await fixture.Instances.PostSimplified(
            token,
            new InstantiationInstance { InstanceOwner = new InstanceOwner { PartyId = PartyId } }
        );
        var created = await response.Read<Instance>();
        Assert.True(
            created.Response.StatusCode == HttpStatusCode.Created,
            $"Instantiation failed with {created.Response.StatusCode}: {created.Data.Body}"
        );
        return new InstanceSession(fixture, token, created);
    }

    /// <summary>Replaces fields of the form data with a JSON patch, as the frontend does.</summary>
    public async Task<ApiResult<DataPatchResponseMultiple>> Patch(params (string Field, object? Value)[] changes)
    {
        string operations = JsonSerializer.Serialize(
            changes.Select(change => new
            {
                op = "replace",
                path = "/" + change.Field,
                value = change.Value,
            })
        );
        using var response = await Fixture.Instances.PatchFormData(
            Token,
            _created,
            new DataPatchRequestMultiple
            {
                Patches = [new(Guid.Parse(ModelElementId), JsonPatchOperation.ParseList(operations))],
                IgnoredValidators = null,
            }
        );
        return await Read<DataPatchResponseMultiple>(response);
    }

    public async Task<ApiResult<AppProcessState>> Next(string? action = null)
    {
        using var response = await Fixture.Instances.ProcessNext(
            Token,
            _created,
            action is null ? null : new ProcessNext { Action = action }
        );
        return await Read<AppProcessState>(response);
    }

    public async Task<ApiResult<AppProcessState>> GetProcess()
    {
        using var response = await Fixture.Instances.GetProcess(Token, _created);
        return await Read<AppProcessState>(response);
    }

    public async Task<Instance> Reload()
    {
        using var response = await Fixture.Instances.Get(Token, _created);
        return (await Read<Instance>(response)).Ok();
    }

    public async Task<ApiResult<List<ValidationIssueWithSource>>> Validate()
    {
        using var response = await Fixture.Instances.ValidateInstance(Token, _created);
        return await Read<List<ValidationIssueWithSource>>(response);
    }

    /// <summary>The form data as Storage holds it, read through the app.</summary>
    public async Task<JsonElement> ReadModel()
    {
        using var download = await Fixture.Instances.Download(Token, _created);
        var form = (InstanceDataDownload.Form)download.Data.Single(d => d.DataType == "model");
        return JsonDocument.Parse(form.Data.Data.Body!).RootElement.Clone();
    }

    public async Task<ApiResult<DataPostResponse>> Upload(string dataType, string fileName, string content)
    {
        using var response = await Fixture.Instances.PostData(
            Token,
            _created,
            dataType,
            System.Text.Encoding.UTF8.GetBytes(content),
            "text/plain",
            fileName,
            useNewEndpoint: true
        );
        return await Read<DataPostResponse>(response);
    }

    public async Task<ApiResult<T>> PostAction<T>(string action)
    {
        using var response = await Fixture.Generic.Post(
            $"{InstancePath}/actions",
            Token,
            JsonContent.Create(new UserActionRequest { Action = action }, options: _webOptions)
        );
        return await Read<T>(response);
    }

    public async Task<ApiResult<T>> Get<T>(string relativePath)
    {
        using var response = await Fixture.Generic.Get($"{InstancePath}/{relativePath}", Token);
        return await Read<T>(response);
    }

    private static async Task<ApiResult<T>> Read<T>(AppFixture.ApiResponse response)
    {
        using var read = await response.Read<T>();
        return new ApiResult<T>(read.Response.StatusCode, read.Data.Model, read.Data.Body);
    }

    public void Dispose() => _created.Dispose();
}
