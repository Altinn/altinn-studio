using System.Net;
using System.Net.Http.Headers;
using Altinn.App.Api.Tests.Data;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Storage;
using Altinn.Platform.Storage.Interface.Models;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

public class DataController_ContentDispositionTests : ApiTestBase
{
    private const string Org = "tdd";
    private const string App = "contributer-restriction";
    private const int InstanceOwnerPartyId = 500600;

    public DataController_ContentDispositionTests(ITestOutputHelper outputHelper)
        : base(outputHelper) { }

    [Theory]
    [InlineData("text/html", null)]
    [InlineData("image/svg+xml", null)]
    [InlineData("text/html", "page.html")]
    [InlineData("text/html", "r\u00e5port \"a\".html")]
    public async Task GetBinaryData_AlwaysSendsContentDispositionAttachment(string contentType, string? filename)
    {
        Guid instanceGuid = new("0fc98a23-fe31-4ef5-8fb9-dd3f479354ce");
        Guid dataGuid = new("cd9204e7-9b83-41b4-b2f2-9b196b4fafcc");

        Instance instance = CreateInstance(
            instanceGuid,
            new DataElement
            {
                Id = dataGuid.ToString(),
                DataType = "specificFileType",
                ContentType = contentType,
                Filename = filename,
            }
        );

        using HttpResponseMessage response = await GetDataElement(
            instance,
            dataGuid,
            dataClient =>
                dataClient
                    .Setup(d =>
                        d.GetBinaryData(
                            InstanceOwnerPartyId,
                            instanceGuid,
                            dataGuid,
                            null,
                            It.IsAny<CancellationToken>()
                        )
                    )
                    .ReturnsAsync(() => new MemoryStream("<html></html>"u8.ToArray()))
        );

        response.Should().HaveStatusCode(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be(contentType);
        response.Content.Headers.ContentDisposition.Should().NotBeNull();
        response.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        // filename is an ASCII fallback; filename* carries the exact name, UTF-8 percent-encoded
        response.Content.Headers.ContentDisposition.FileNameStar.Should().Be(filename);
    }

    [Fact]
    public async Task GetFormData_HasNoContentDisposition()
    {
        // Uses the file-backed test storage, with an instance of its own so that tests in other classes
        // that prepare and delete their instances in parallel do not interfere.
        Guid instanceGuid = new("7c3b6d1e-4a52-4f0e-9b6a-2d8f1e5a9c40");
        string formElementId = "c52f40dd-11d1-4e24-b13b-4fcfdf6ca1c6";
        TestData.PrepareInstance(Org, App, InstanceOwnerPartyId, instanceGuid);

        HttpClient client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId, authenticationLevel: 2);

        using HttpResponseMessage response = await client.GetAsync(
            $"/{Org}/{App}/instances/{InstanceOwnerPartyId}/{instanceGuid}/data/{formElementId}"
        );

        response.Should().HaveStatusCode(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        response.Content.Headers.ContentDisposition.Should().BeNull();
    }

    private static Instance CreateInstance(Guid instanceGuid, DataElement dataElement) =>
        new()
        {
            Id = $"{InstanceOwnerPartyId}/{instanceGuid}",
            AppId = $"{Org}/{App}",
            Org = Org,
            InstanceOwner = new InstanceOwner { PartyId = InstanceOwnerPartyId.ToString() },
            Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = "Task_1" } },
            Data = [dataElement],
        };

    private async Task<HttpResponseMessage> GetDataElement(
        Instance instance,
        Guid dataGuid,
        Action<Mock<IDataClient>> setupDataClient
    )
    {
        Guid instanceGuid = Guid.Parse(instance.Id.Split('/')[1]);
        Mock<IDataClient> dataClient = new();
        // The app resolves the metadata and mutation clients by casting the registered IDataClient.
        dataClient.As<IDataClientWithStorageMetadata>();
        dataClient.As<IInstanceMutationClient>();
        setupDataClient(dataClient);

        Mock<IInstanceClient> instanceClient = new();
        Mock<IInstanceClientWithStorageMetadata> metadataInstanceClient =
            instanceClient.As<IInstanceClientWithStorageMetadata>();
        metadataInstanceClient
            .Setup(i =>
                i.GetInstanceWithStorageMetadata(
                    App,
                    Org,
                    InstanceOwnerPartyId,
                    instanceGuid,
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceWithStorageMetadata(instance, new StorageVersionMetadata()));
        instanceClient
            .Setup(i =>
                i.GetInstance(App, Org, InstanceOwnerPartyId, instanceGuid, null, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(instance);
        instanceClient
            .Setup(i =>
                i.UpdateReadStatus(InstanceOwnerPartyId, instanceGuid, "read", null, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(instance);

        OverrideServicesForThisTest = (services) =>
        {
            services.AddTransient(_ => dataClient.Object);
            services.AddTransient(_ => instanceClient.Object);
        };

        HttpClient client = GetRootedClient(Org, App);
        string token = TestAuthentication.GetUserToken(1337, InstanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        return await client.GetAsync($"/{Org}/{App}/instances/{InstanceOwnerPartyId}/{instanceGuid}/data/{dataGuid}");
    }
}
