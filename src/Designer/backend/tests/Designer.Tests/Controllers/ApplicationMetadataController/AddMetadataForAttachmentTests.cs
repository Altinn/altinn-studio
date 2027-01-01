using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Mime;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Studio.Designer.Models.App;
using Designer.Tests.Controllers.ApiTests;
using Designer.Tests.Helpers;
using Designer.Tests.Utils;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Designer.Tests.Controllers.ApplicationMetadataController;

public class AddMetadataForAttachmentTests
    : DesignerEndpointsTestsBase<AddMetadataForAttachmentTests>,
        IClassFixture<WebApplicationFactory<Program>>
{
    private static string VersionPrefix(string org, string repository) => $"/designer/api/{org}/{repository}/metadata";

    public AddMetadataForAttachmentTests(WebApplicationFactory<Program> factory)
        : base(factory) { }

    [Theory]
    [MemberData(nameof(TestData))]
    public async Task AddMetadataForAttachment_WhenExists_ShouldReturnConflict(
        string org,
        string app,
        string developer,
        DataType payload
    )
    {
        string targetRepository = TestDataHelper.GenerateTestRepoName();
        await CopyRepositoryForTest(org, app, developer, targetRepository);

        string url = $"{VersionPrefix(org, targetRepository)}/attachment-component";

        // payload
        using var payloadContent = new StringContent(
            JsonSerializer.Serialize(payload, JsonSerializerOptions),
            Encoding.UTF8,
            MediaTypeNames.Application.Json
        );
        using var response = await HttpClient.PostAsync(url, payloadContent);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string applicationMetadataFile = await File.ReadAllTextAsync(
            Path.Combine(TestRepoPath, "App", "config", "applicationmetadata.json")
        );
        var applicationMetadata = JsonSerializer.Deserialize<ApplicationMetadata>(
            applicationMetadataFile,
            JsonSerializerOptions
        );

        var attachmentDataType = applicationMetadata.DataTypes.Single(x => x.Id == payload.Id);

        Assert.Equal(payload.MaxCount, attachmentDataType.MaxCount);
        Assert.Equal(payload.MaxSize, attachmentDataType.MaxSize);
        Assert.Equal(payload.MinCount, attachmentDataType.MinCount);
    }

    [Fact]
    public async Task AddMetadataForAttachment_InParallel_KeepsEveryAttachment()
    {
        string targetRepository = TestDataHelper.GenerateTestRepoName();
        await CopyRepositoryForTest("ttd", "hvem-er-hvem", "testUser", targetRepository);
        string url = $"{VersionPrefix("ttd", targetRepository)}/attachment-component";
        // One token for all requests, since the client otherwise gets a new one, and its cookie, for each.
        using HttpResponseMessage user = await HttpClient.GetAsync("/designer/api/user/current");
        string xsrfToken = AuthenticationUtil.GetXsrfTokenFromCookie(user.Headers.GetValues("Set-Cookie"));
        string[] ids = [.. Enumerable.Range(1, 10).Select(i => $"attachment-{i}")];

        HttpStatusCode[] statuses = await Task.WhenAll(
            ids.Select(async id =>
            {
                using HttpRequestMessage request = new(HttpMethod.Post, url)
                {
                    Content = JsonContent.Create(
                        new DataType { Id = id, TaskIds = ["Task_1"] },
                        options: JsonSerializerOptions
                    ),
                };
                request.AddXsrfToken(xsrfToken);
                using HttpResponseMessage response = await HttpClient.SendAsync(request);
                return response.StatusCode;
            })
        );

        Assert.All(statuses, status => Assert.Equal(HttpStatusCode.OK, status));
        string saved = await File.ReadAllTextAsync(
            Path.Combine(TestRepoPath, "App", "config", "applicationmetadata.json")
        );
        ApplicationMetadata metadata = JsonSerializer.Deserialize<ApplicationMetadata>(saved, JsonSerializerOptions);
        Assert.Equal(ids.Order(), metadata.DataTypes.Select(d => d.Id).Intersect(ids).Order());
    }

    [Theory]
    [InlineData(
        @"{ ""id"": ""testId"", ""taskId"": ""Task_1"", ""maxCount"": 1, ""minCount"": 1, ""maxSize"": 25 }",
        true
    )]
    [InlineData(
        @"{ ""id"": ""testId"", ""taskId"": ""Task_1"", ""maxCount"": 1, ""minCount"": 1, ""maxSize"": 25, ""enableFileScan"": false }",
        false
    )]
    [InlineData(
        @"{ ""id"": ""testId"", ""taskId"": ""Task_1"", ""maxCount"": 1, ""minCount"": 1, ""maxSize"": 25, ""enableFileScan"": true }",
        true
    )]
    [InlineData(
        @"{ ""id"": ""testId"", ""taskId"": ""Task_1"", ""maxCount"": 1, ""minCount"": 1, ""maxSize"": 25, ""enableFileScan"": null }",
        true
    )]
    public async Task AddMetadataForAttachment_ShouldEnableFileScanUnlessPayloadDisablesIt(
        string payload,
        bool expectedEnableFileScan
    )
    {
        string targetRepository = TestDataHelper.GenerateTestRepoName();
        await CopyRepositoryForTest("ttd", "hvem-er-hvem", "testUser", targetRepository);

        string url = $"{VersionPrefix("ttd", targetRepository)}/attachment-component";
        using var payloadContent = new StringContent(payload, Encoding.UTF8, MediaTypeNames.Application.Json);
        using var response = await HttpClient.PostAsync(url, payloadContent);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string applicationMetadataFile = await File.ReadAllTextAsync(
            Path.Combine(TestRepoPath, "App", "config", "applicationmetadata.json")
        );
        var applicationMetadata = JsonSerializer.Deserialize<ApplicationMetadata>(
            applicationMetadataFile,
            JsonSerializerOptions
        );

        var attachmentDataType = applicationMetadata.DataTypes.Single(x => x.Id == "testId");
        Assert.Equal(expectedEnableFileScan, attachmentDataType.EnableFileScan);
    }

    /// <summary>
    /// Only 4 parameters are expected in a theory for payload
    /// </summary>
    public static IEnumerable<object[]> TestData =>
        new List<object[]>
        {
            new object[]
            {
                "ttd",
                "hvem-er-hvem",
                "testUser",
                new DataType
                {
                    Id = "testId",
                    MaxCount = 1,
                    MaxSize = 25,
                    MinCount = 1,
                },
            },
        };
}
