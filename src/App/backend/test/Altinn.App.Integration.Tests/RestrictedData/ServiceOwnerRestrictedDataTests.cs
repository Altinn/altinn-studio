using System.Net;
using System.Net.Http.Json;
using System.Text;
using Altinn.App.Api.Models;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Xunit.Abstractions;

namespace Altinn.App.Integration.Tests.RestrictedData;

/// <summary>
/// A data type with <c>actionRequiredToRead</c> and <c>actionRequiredToWrite</c> whose actions the policy gives to
/// users only, not to the org. Storage lets the org that owns the app past the required actions, so the app's own
/// check is what refuses the service owner through the app's API.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ServiceOwnerRestrictedDataTests(ITestOutputHelper output, AppFixtureClassFixture classFixture)
    : IClassFixture<AppFixtureClassFixture>
{
    private const string Scenario = "restricted-data-service-owner";
    private const string RestrictedDataType = "restricted";
    private const string OpenDataType = "model";

    public enum Operation
    {
        ReadData,
        PutData,
        PatchData,
        CreateData,
        DeleteData,
        AddTag,
        SetTags,
        SetUserDefinedMetadata,
    }

    [Fact]
    public async Task ServiceOwner_InstanceListsOnlyTheDataItMayRead()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, Scenario);
        var fixture = fixtureScope.Fixture;
        var (instance, _) = await CreateInstance(fixture);
        var serviceOwnerToken = await fixture.Auth.GetServiceOwnerToken();

        using var response = await fixture.Generic.Get(InstancePath(instance), serviceOwnerToken);
        using var read = await response.Read<Instance>();

        Assert.True(read.Response.IsSuccessStatusCode, read.Data.Body);
        var dataTypes = read.Data.Model!.Data.Select(dataElement => dataElement.DataType).ToList();
        Assert.Contains(OpenDataType, dataTypes);
        Assert.DoesNotContain(RestrictedDataType, dataTypes);
    }

    [Fact]
    public async Task User_WithTheActions_ReadsTheRestrictedData()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, Scenario);
        var fixture = fixtureScope.Fixture;
        var (instance, userToken) = await CreateInstance(fixture);

        using var response = await fixture.Generic.Get(DataPath(instance, Restricted(instance).Id), userToken);

        Assert.Equal(HttpStatusCode.OK, response.Response.StatusCode);
    }

    [Fact]
    public async Task ServiceOwner_ReadsDataWithoutARequiredAction()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, Scenario);
        var fixture = fixtureScope.Fixture;
        var (instance, _) = await CreateInstance(fixture);
        var serviceOwnerToken = await fixture.Auth.GetServiceOwnerToken();
        var open = instance.Data.Single(dataElement => dataElement.DataType == OpenDataType);

        using var response = await fixture.Generic.Get(DataPath(instance, open.Id), serviceOwnerToken);

        Assert.Equal(HttpStatusCode.OK, response.Response.StatusCode);
    }

    [Theory]
    [InlineData(Operation.ReadData)]
    [InlineData(Operation.PutData)]
    [InlineData(Operation.PatchData)]
    [InlineData(Operation.CreateData)]
    [InlineData(Operation.DeleteData)]
    [InlineData(Operation.AddTag)]
    [InlineData(Operation.SetTags)]
    [InlineData(Operation.SetUserDefinedMetadata)]
    public async Task ServiceOwner_WithoutTheActionsInThePolicy_IsForbidden(Operation operation)
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, Scenario);
        var fixture = fixtureScope.Fixture;
        var (instance, userToken) = await CreateInstance(fixture);
        var serviceOwnerToken = await fixture.Auth.GetServiceOwnerToken();
        var restricted = Restricted(instance);

        using var response = await Send(fixture, serviceOwnerToken, instance, restricted, operation);

        string body = await response.Response.Content.ReadAsStringAsync();
        Assert.True(
            response.Response.StatusCode == HttpStatusCode.Forbidden,
            $"{operation}: {(int)response.Response.StatusCode} {body}"
        );
        // The app's own check refused, not Storage, which lets the org past the required actions
        Assert.Contains($"Access denied for data element of type {RestrictedDataType}", body);

        // The restricted element is as the user left it
        using var after = await fixture.Generic.Get(InstancePath(instance), userToken);
        using var readAfter = await after.Read<Instance>();
        var restrictedAfter = Assert.Single(
            readAfter.Data.Model!.Data,
            dataElement => dataElement.DataType == RestrictedDataType
        );
        Assert.Equal(restricted.Id, restrictedAfter.Id);
        Assert.Equal(restricted.LastChanged, restrictedAfter.LastChanged);
        Assert.Empty(restrictedAfter.Tags ?? []);
        Assert.Empty(restrictedAfter.UserDefinedMetadata ?? []);
    }

    [Fact]
    public async Task User_WithTheActions_GetsTheRestrictedDataInTheFormBootstrap()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, Scenario);
        var fixture = fixtureScope.Fixture;
        var (instance, userToken, marker) = await CreateInstanceWithMarker(fixture);

        using var response = await fixture.Generic.Get(BootstrapPath(instance), userToken);
        string body = await response.Response.Content.ReadAsStringAsync();

        Assert.True(response.Response.IsSuccessStatusCode, body);
        Assert.Contains(marker, body);
    }

    [Fact]
    public async Task ServiceOwner_WithoutTheActionsInThePolicy_GetsNoRestrictedDataInTheFormBootstrap()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, Scenario);
        var fixture = fixtureScope.Fixture;
        var (instance, _, marker) = await CreateInstanceWithMarker(fixture);
        var serviceOwnerToken = await fixture.Auth.GetServiceOwnerToken();

        using var response = await fixture.Generic.Get(BootstrapPath(instance), serviceOwnerToken);
        string body = await response.Response.Content.ReadAsStringAsync();

        Assert.True((int)response.Response.StatusCode < 500, body);
        Assert.DoesNotContain(marker, body);
    }

    [Fact]
    public async Task User_WithTheActions_CopiesTheRestrictedData()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, Scenario);
        var fixture = fixtureScope.Fixture;
        var (source, userToken, marker) = await CreateArchivedInstanceWithMarker(fixture);

        using var response = await PostCopy(fixture, userToken, source);
        using var read = await response.Read<Instance>();

        Assert.True(read.Response.IsSuccessStatusCode, read.Data.Body ?? read.Data.Exception?.ToString());
        Assert.True(await RestrictedDataContains(fixture, userToken, read.Data.Model!, marker));
    }

    [Fact]
    public async Task ServiceOwner_WithoutTheActionsInThePolicy_DoesNotCopyTheRestrictedData()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, Scenario);
        var fixture = fixtureScope.Fixture;
        var (source, userToken, marker) = await CreateArchivedInstanceWithMarker(fixture);
        var serviceOwnerToken = await fixture.Auth.GetServiceOwnerToken();

        using var response = await PostCopy(fixture, serviceOwnerToken, source);
        using var read = await response.Read<Instance>();

        Assert.True((int)read.Response.StatusCode < 500, read.Data.Body ?? read.Data.Exception?.ToString());
        // Refusing the copy, or copying without the restricted data, both keep the data where it was
        if (read.Response.IsSuccessStatusCode)
        {
            Assert.False(await RestrictedDataContains(fixture, userToken, read.Data.Model!, marker));
        }
    }

    private static Task<AppFixture.ApiResponse> Send(
        AppFixture fixture,
        string token,
        Instance instance,
        DataElement restricted,
        Operation operation
    )
    {
        string dataPath = DataPath(instance, restricted.Id);
        return operation switch
        {
            Operation.ReadData => fixture.Generic.Get(dataPath, token),
            Operation.PutData => fixture.Generic.Send(
                HttpMethod.Put,
                dataPath,
                token,
                JsonContent.Create(new { property1 = "changed by the service owner" })
            ),
            Operation.PatchData => fixture.Generic.Send(
                HttpMethod.Patch,
                $"{InstancePath(instance)}/data",
                token,
                new StringContent(
                    $$"""
                    {
                      "patches": [
                        {
                          "dataElementId": "{{restricted.Id}}",
                          "patch": [{ "op": "add", "path": "/property1", "value": "changed by the service owner" }]
                        }
                      ],
                      "ignoredValidators": []
                    }
                    """,
                    Encoding.UTF8,
                    "application/json"
                )
            ),
            Operation.CreateData => fixture.Generic.Post(
                $"{InstancePath(instance)}/data/type/{RestrictedDataType}",
                token,
                JsonContent.Create(new { property1 = "created by the service owner" })
            ),
            Operation.DeleteData => fixture.Generic.Send(HttpMethod.Delete, dataPath, token),
            Operation.AddTag => fixture.Generic.Post(
                $"{dataPath}/tags",
                token,
                JsonContent.Create("service-owner-tag")
            ),
            Operation.SetTags => fixture.Generic.Send(
                HttpMethod.Put,
                $"{dataPath}/tags",
                token,
                JsonContent.Create(new SetTagsRequest { Tags = ["service-owner-tag"] })
            ),
            Operation.SetUserDefinedMetadata => fixture.Generic.Send(
                HttpMethod.Put,
                $"{dataPath}/user-defined-metadata",
                token,
                JsonContent.Create(
                    new UserDefinedMetadataDto
                    {
                        UserDefinedMetadata = [new KeyValueEntry { Key = "set-by", Value = "service-owner" }],
                    }
                )
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
        };
    }

    /// <summary>
    /// Creates an instance as a user who holds the actions. Task start creates the restricted element in a workflow
    /// callback, as the service owner.
    /// </summary>
    private static async Task<(Instance Instance, string UserToken)> CreateInstance(AppFixture fixture)
    {
        var userToken = await fixture.Auth.GetUserToken(userId: 1337);
        using var response = await fixture.Instances.PostSimplified(
            userToken,
            new InstantiationInstance { InstanceOwner = new InstanceOwner { PartyId = "501337" } }
        );
        using var read = await response.Read<Instance>();
        Assert.True(read.Response.IsSuccessStatusCode, read.Data.Body ?? read.Data.Exception?.ToString());

        // Read it again as the user, so the instance lists every element task start created
        using var instanceResponse = await fixture.Instances.Get(userToken, read);
        using var readInstance = await instanceResponse.Read<Instance>();
        Assert.True(readInstance.Response.IsSuccessStatusCode, readInstance.Data.Body);
        var instance = readInstance.Data.Model!;
        Assert.Contains(instance.Data, dataElement => dataElement.DataType == RestrictedDataType);
        return (instance, userToken);
    }

    /// <summary>
    /// Creates an instance as the user and sets a marker in its restricted data, which the service owner must not get.
    /// </summary>
    private static async Task<(Instance Instance, string UserToken, string Marker)> CreateInstanceWithMarker(
        AppFixture fixture
    )
    {
        var (instance, userToken) = await CreateInstance(fixture);
        string marker = $"restricted-marker-{Guid.NewGuid()}";
        using var response = await fixture.Generic.Send(
            HttpMethod.Patch,
            $"{InstancePath(instance)}/data",
            userToken,
            new StringContent(
                $$"""
                {
                  "patches": [
                    {
                      "dataElementId": "{{Restricted(instance).Id}}",
                      "patch": [{ "op": "add", "path": "/property1", "value": "{{marker}}" }]
                    }
                  ],
                  "ignoredValidators": []
                }
                """,
                Encoding.UTF8,
                "application/json"
            )
        );
        Assert.True(response.Response.IsSuccessStatusCode, await response.Response.Content.ReadAsStringAsync());
        return (instance, userToken, marker);
    }

    /// <summary>
    /// Creates an instance with the marker, and ends its process as the user, so it is archived and can be copied.
    /// </summary>
    private static async Task<(Instance Instance, string UserToken, string Marker)> CreateArchivedInstanceWithMarker(
        AppFixture fixture
    )
    {
        var (instance, userToken, marker) = await CreateInstanceWithMarker(fixture);
        using var instanceResponse = await fixture.Generic.Get(InstancePath(instance), userToken);
        using var readInstance = await instanceResponse.Read<Instance>();
        using var processNext = await fixture.Instances.ProcessNext(userToken, readInstance);
        Assert.True(processNext.Response.IsSuccessStatusCode, await processNext.Response.Content.ReadAsStringAsync());

        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            using var response = await fixture.Generic.Get(InstancePath(instance), userToken);
            using var read = await response.Read<Instance>();
            if (read.Data.Model?.Status?.IsArchived is true)
            {
                return (read.Data.Model, userToken, marker);
            }

            Assert.True(DateTime.UtcNow < deadline, $"The instance was not archived: {read.Data.Body}");
            await Task.Delay(500);
        }
    }

    private static Task<AppFixture.ApiResponse> PostCopy(AppFixture fixture, string token, Instance source) =>
        fixture.Instances.PostSimplified(
            token,
            new InstantiationInstance
            {
                InstanceOwner = new InstanceOwner { PartyId = source.InstanceOwner.PartyId },
                SourceInstanceId = source.Id,
            }
        );

    /// <summary>
    /// Whether any restricted element of <paramref name="instance"/> holds <paramref name="marker"/>, read as the user.
    /// </summary>
    private static async Task<bool> RestrictedDataContains(
        AppFixture fixture,
        string userToken,
        Instance instance,
        string marker
    )
    {
        using var instanceResponse = await fixture.Generic.Get(InstancePath(instance), userToken);
        using var readInstance = await instanceResponse.Read<Instance>();
        Assert.True(readInstance.Response.IsSuccessStatusCode, readInstance.Data.Body);
        foreach (
            var dataElement in readInstance.Data.Model!.Data.Where(dataElement =>
                dataElement.DataType == RestrictedDataType
            )
        )
        {
            using var dataResponse = await fixture.Generic.Get(DataPath(instance, dataElement.Id), userToken);
            string body = await dataResponse.Response.Content.ReadAsStringAsync();
            Assert.True(dataResponse.Response.IsSuccessStatusCode, body);
            if (body.Contains(marker, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string BootstrapPath(Instance instance) =>
        $"{InstancePath(instance)}/bootstrap-form/{RestrictedDataType}";

    private static DataElement Restricted(Instance instance) =>
        instance.Data.Single(dataElement => dataElement.DataType == RestrictedDataType);

    private static string InstancePath(Instance instance) => $"/ttd/basic/instances/{instance.Id}";

    private static string DataPath(Instance instance, string dataElementId) =>
        $"{InstancePath(instance)}/data/{dataElementId}";
}
