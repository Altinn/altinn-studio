using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Models;
using Designer.Tests.Controllers.ApiTests;
using Designer.Tests.Utils;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Designer.Tests.Controllers.ProcessModelingController;

public class RequireActionOnDataTypeTests
    : DesignerEndpointsTestsBase<RequireActionOnDataTypeTests>,
        IClassFixture<WebApplicationFactory<Program>>
{
    private const string Org = "ttd";
    private const string App = "empty-app";
    private const string Developer = "testUser";
    private const string ExistingDataTypeId = "ref-data-as-pdf";

    public RequireActionOnDataTypeTests(WebApplicationFactory<Program> factory)
        : base(factory) { }

    [Fact]
    public async Task RequireActionOnDataType_WhenTheDataTypeExists_RequiresTheActionToReadAndWrite()
    {
        string targetRepository = await CopyRepository();

        using HttpResponseMessage response = await Put(targetRepository, ExistingDataTypeId, "signature-access");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        DataType dataType = Assert.Single(ReadMetadata(targetRepository).DataTypes);
        Assert.Equal("signature-access", dataType.ActionRequiredToRead);
        Assert.Equal("signature-access", dataType.ActionRequiredToWrite);
    }

    [Fact]
    public async Task RequireActionOnDataType_WhenTheDataTypeIsGone_ReturnsNotFoundAndAddsNothing()
    {
        string targetRepository = await CopyRepository();
        string metadataBefore = ReadMetadataFile(targetRepository);

        using HttpResponseMessage response = await Put(targetRepository, "removed-data-type", "signature-access");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(metadataBefore, ReadMetadataFile(targetRepository));
    }

    [Fact]
    public async Task RequireActionOnDataType_WithoutAnAction_ReturnsBadRequest()
    {
        string targetRepository = await CopyRepository();

        using HttpResponseMessage response = await Put(targetRepository, ExistingDataTypeId, " ");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private async Task<string> CopyRepository()
    {
        string targetRepository = TestDataHelper.GenerateTestRepoName();
        await CopyRepositoryForTest(Org, App, Developer, targetRepository);
        return targetRepository;
    }

    private async Task<HttpResponseMessage> Put(string repository, string dataTypeId, string action)
    {
        string url =
            $"/designer/api/{Org}/{repository}/process-modelling/data-type/{dataTypeId}/required-action?action={action}";
        using var request = new HttpRequestMessage(HttpMethod.Put, url);
        return await HttpClient.SendAsync(request);
    }

    private static string ReadMetadataFile(string repository) =>
        TestDataHelper.GetFileFromRepo(Org, repository, Developer, "App/config/applicationmetadata.json");

    private static Application ReadMetadata(string repository) =>
        JsonSerializer.Deserialize<Application>(
            ReadMetadataFile(repository),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }
        );
}
