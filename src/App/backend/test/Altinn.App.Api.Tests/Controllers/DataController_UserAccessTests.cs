using System.Net;
using System.Text;
using Altinn.App.Api.Tests.Data;
using Altinn.Platform.Storage.Interface.Models;
using App.IntegrationTests.Mocks.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

public class DataController_UserAccessTests : ApiTestBase
{
    const string OrgId = "tdd";
    const string AppId = "contributer-restriction";

    public DataController_UserAccessTests(ITestOutputHelper outputHelper)
        : base(outputHelper) { }

    [Theory]
    [InlineData("userInteractionUnspecified", false, HttpStatusCode.Created)]
    [InlineData("userInteractionUnspecified", true, HttpStatusCode.Created)]
    [InlineData("disallowUserCreate", false, HttpStatusCode.BadRequest)]
    [InlineData("disallowUserCreate", true, HttpStatusCode.Created)]
    public async Task CreateDataElement_ImplementsAndValidates_AllowUserCreateProperty(
        string dataModelId,
        bool actAsOrg,
        HttpStatusCode expectedStatusCode
    )
    {
        // Arrange
        var instance = await CreateAppInstance(actAsOrg);

        // Act
        var response = await instance.AuthenticatedClient.PostAsync(
            $"/{instance.Org}/{instance.App}/instances/{instance.Id}/data?dataType={dataModelId}",
            null
        );

        // Assert
        response.Should().HaveStatusCode(expectedStatusCode);

        TestData.DeleteInstanceAndData(OrgId, AppId, instance.Id);
    }

    [Theory]
    [InlineData("userInteractionUnspecified", false, HttpStatusCode.OK)]
    [InlineData("userInteractionUnspecified", true, HttpStatusCode.OK)]
    [InlineData("disallowUserDelete", false, HttpStatusCode.BadRequest)]
    [InlineData("disallowUserDelete", true, HttpStatusCode.OK)]
    public async Task DeleteDataElement_ImplementsAndValidates_AllowUserDeleteProperty(
        string dataModelId,
        bool instantiateAsOrg,
        HttpStatusCode expectedStatusCode
    )
    {
        // Arrange
        var instance = await CreateAppInstance(instantiateAsOrg);

        /* Create a datamodel so we have something to delete */
        using var systemClient = GetRootedOrgClient(OrgId, AppId, serviceOwnerOrg: OrgId);
        var createResponse = await systemClient.PostAsync(
            $"/{instance.Org}/{instance.App}/instances/{instance.Id}/data?dataType={dataModelId}",
            null
        );
        var createResponseParsed = await VerifyStatusAndDeserialize<DataElement>(
            createResponse,
            HttpStatusCode.Created
        );

        // Act
        var response = await instance.AuthenticatedClient.DeleteAsync(
            $"/{instance.Org}/{instance.App}/instances/{instance.Id}/data/{createResponseParsed.Id}"
        );

        // Assert
        response.Should().HaveStatusCode(expectedStatusCode);

        TestData.DeleteInstanceAndData(OrgId, AppId, instance.Id);
    }

    [Fact]
    public async Task DeleteDataElement_OfADataModelThatFeedsDerivedFields_LeavesTheFieldsAlone()
    {
        const string DataTypeId = "userInteractionUnspecified";
        OverrideServicesForThisTest = services =>
            services.AddSingleton(
                AppFilesMutationHook.ApplicationMetadata(appMetadata =>
                {
                    appMetadata.DataFields =
                    [
                        new DataField
                        {
                            Id = "name",
                            DataTypeId = DataTypeId,
                            Path = "melding.name",
                        },
                    ];
                    appMetadata.PresentationFields =
                    [
                        new DataField
                        {
                            Id = "name",
                            DataTypeId = DataTypeId,
                            Path = "melding.name",
                        },
                    ];
                })
            );
        var instance = await CreateAppInstance(actAsOrg: false);
        string instanceUrl = $"/{instance.Org}/{instance.App}/instances/{instance.Id}";
        using var createResponse = await instance.AuthenticatedClient.PostAsync(
            $"{instanceUrl}/data?dataType={DataTypeId}",
            new StringContent("<Skjema><melding><name>Ola</name></melding></Skjema>", Encoding.UTF8, "application/xml")
        );
        var created = await VerifyStatusAndDeserialize<DataElement>(createResponse, HttpStatusCode.Created);
        Instance beforeDelete = await GetInstance(instance, instanceUrl);
        Assert.Equal("Ola", beforeDelete.DataValues?["name"]);
        Assert.Equal("Ola", beforeDelete.PresentationTexts?["name"]);

        using var response = await instance.AuthenticatedClient.DeleteAsync($"{instanceUrl}/data/{created.Id}");

        response.Should().HaveStatusCode(HttpStatusCode.OK);
        Instance afterDelete = await GetInstance(instance, instanceUrl);
        Assert.Equal("Ola", afterDelete.DataValues?["name"]);
        Assert.Equal("Ola", afterDelete.PresentationTexts?["name"]);

        TestData.DeleteInstanceAndData(OrgId, AppId, instance.Id);
    }

    private async Task<Instance> GetInstance(AppInstance instance, string instanceUrl)
    {
        using var response = await instance.AuthenticatedClient.GetAsync(instanceUrl);
        return await VerifyStatusAndDeserialize<Instance>(response, HttpStatusCode.OK);
    }

    private async Task<AppInstance> CreateAppInstance(bool actAsOrg)
    {
        var instanceOwnerPartyId = 501337;
        var userId = 1337;
        HttpClient client = actAsOrg
            ? GetRootedOrgClient(OrgId, AppId, serviceOwnerOrg: OrgId)
            : GetRootedUserClient(OrgId, AppId, userId, instanceOwnerPartyId);

        var response = await client.PostAsync(
            $"{OrgId}/{AppId}/instances/?instanceOwnerPartyId={instanceOwnerPartyId}",
            null
        );
        var createResponseParsed = await VerifyStatusAndDeserialize<Instance>(response, HttpStatusCode.Created);

        return new AppInstance(createResponseParsed.Id, OrgId, AppId, client);
    }

    private record AppInstance(string Id, string Org, string App, HttpClient AuthenticatedClient);
}
