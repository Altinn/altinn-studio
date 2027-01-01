using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Mime;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Models.App;
using Designer.Tests.Controllers.ApiTests;
using Designer.Tests.Utils;
using Microsoft.AspNetCore.Mvc.Testing;
using SharedResources.Tests;
using Xunit;

namespace Designer.Tests.Controllers.ApplicationMetadataController;

public class UpdateApplicationMetadataTests
    : DesignerEndpointsTestsBase<UpdateApplicationMetadataTests>,
        IClassFixture<WebApplicationFactory<Program>>
{
    private const string Org = "ttd";
    private const string Developer = "testUser";
    private const string MetadataFilePath = "App/config/applicationmetadata.json";
    private const string ShowFullNationalIdentityNumberKey = "showFullNationalIdentityNumber";

    private static string VersionPrefix(string org, string repository) => $"/designer/api/{org}/{repository}/metadata";

    public UpdateApplicationMetadataTests(WebApplicationFactory<Program> factory)
        : base(factory) { }

    [Theory]
    [InlineData("ttd", "hvem-er-hvem", "testUser", "App/config/applicationmetadata.json")]
    public async Task UpdateApplicationMetadata_WhenExists_ShouldReturnConflict(
        string org,
        string app,
        string developer,
        string metadataToUpdate
    )
    {
        string targetRepository = TestDataHelper.GenerateTestRepoName();
        await CopyRepositoryForTest(org, app, developer, targetRepository);

        string metadata = SharedResourcesHelper.LoadTestDataAsString(metadataToUpdate);
        string expectedMetadataJson = JsonSerializer.Serialize(
            JsonSerializer.Deserialize<ApplicationMetadata>(metadata, JsonSerializerOptions),
            JsonSerializerOptions
        );

        string url = VersionPrefix(org, targetRepository);

        using var response = await HttpClient.PutAsync(
            url,
            new StringContent(metadata, Encoding.UTF8, MediaTypeNames.Application.Json)
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string responseContent = await response.Content.ReadAsStringAsync();
        Assert.True(JsonUtils.DeepEquals(expectedMetadataJson, responseContent));
        string fileFromRepo = TestDataHelper.GetFileFromRepo(
            org,
            targetRepository,
            developer,
            "App/config/applicationmetadata.json"
        );
        Assert.True(JsonUtils.DeepEquals(expectedMetadataJson, fileFromRepo));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateApplicationMetadata_WithShowFullNationalIdentityNumber_ShouldKeepTheValue(
        bool showFullNationalIdentityNumber
    )
    {
        string targetRepository = await CopyHvemErHvemForTest();
        JsonObject metadata = ReadMetadataFile(targetRepository);
        metadata[ShowFullNationalIdentityNumberKey] = showFullNationalIdentityNumber;

        using var response = await PutMetadata(targetRepository, metadata);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonObject responseMetadata = await ReadMetadataResponse(response);
        Assert.Equal(
            showFullNationalIdentityNumber,
            responseMetadata[ShowFullNationalIdentityNumberKey]?.GetValue<bool>()
        );
        Assert.Equal(
            showFullNationalIdentityNumber,
            ReadMetadataFile(targetRepository)[ShowFullNationalIdentityNumberKey]?.GetValue<bool>()
        );
    }

    [Fact]
    public async Task UpdateApplicationMetadata_WithoutShowFullNationalIdentityNumber_ShouldNotAddIt()
    {
        string targetRepository = await CopyHvemErHvemForTest();
        JsonObject metadata = ReadMetadataFile(targetRepository);
        Assert.DoesNotContain(metadata, IsShowFullNationalIdentityNumber);

        using var response = await PutMetadata(targetRepository, metadata);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(await ReadMetadataResponse(response), IsShowFullNationalIdentityNumber);
        Assert.DoesNotContain(ReadMetadataFile(targetRepository), IsShowFullNationalIdentityNumber);
    }

    private async Task<string> CopyHvemErHvemForTest()
    {
        string targetRepository = TestDataHelper.GenerateTestRepoName();
        await CopyRepositoryForTest(Org, "hvem-er-hvem", Developer, targetRepository);
        return targetRepository;
    }

    private Task<HttpResponseMessage> PutMetadata(string repository, JsonObject metadata) =>
        HttpClient.PutAsync(
            VersionPrefix(Org, repository),
            new StringContent(metadata.ToJsonString(), Encoding.UTF8, MediaTypeNames.Application.Json)
        );

    private static async Task<JsonObject> ReadMetadataResponse(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync()).AsObject();

    private static JsonObject ReadMetadataFile(string repository) =>
        JsonNode.Parse(TestDataHelper.GetFileFromRepo(Org, repository, Developer, MetadataFilePath)).AsObject();

    // Any casing, so that a PascalCase copy of the key counts as added.
    private static bool IsShowFullNationalIdentityNumber(KeyValuePair<string, JsonNode> property) =>
        string.Equals(property.Key, ShowFullNationalIdentityNumberKey, StringComparison.OrdinalIgnoreCase);
}
