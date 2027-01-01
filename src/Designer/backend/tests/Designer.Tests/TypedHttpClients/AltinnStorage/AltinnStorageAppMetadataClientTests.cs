using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.App;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.TypedHttpClients.AltinnStorage;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Designer.Tests.TypedHttpClients.AltinnStorage;

public class AltinnStorageAppMetadataClientTests
{
    private const string Org = "ttd";
    private const string App = "app";
    private const string Environment = "tt02";
    private const string ShowFullNationalIdentityNumberKey = "showFullNationalIdentityNumber";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpsertApplicationMetadata_FromModel_ShouldSendShowFullNationalIdentityNumber(
        bool showFullNationalIdentityNumber
    )
    {
        var storage = new StorageHandler(MetadataJson(showFullNationalIdentityNumber));
        AltinnStorageAppMetadataClient client = CreateClient(storage);

        ApplicationMetadata applicationMetadata = await client.GetApplicationMetadataAsync(
            AltinnRepoContext.FromOrgRepo(Org, App),
            Environment
        );
        await client.UpsertApplicationMetadata(Org, App, applicationMetadata, Environment);

        Assert.Equal(
            showFullNationalIdentityNumber,
            FindShowFullNationalIdentityNumber(storage.PostedJson)?.GetValue<bool>()
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpsertApplicationMetadata_FromJson_ShouldSendShowFullNationalIdentityNumber(
        bool showFullNationalIdentityNumber
    )
    {
        var storage = new StorageHandler();
        AltinnStorageAppMetadataClient client = CreateClient(storage);

        await client.UpsertApplicationMetadata(Org, App, MetadataJson(showFullNationalIdentityNumber), Environment);

        Assert.Equal(
            showFullNationalIdentityNumber,
            FindShowFullNationalIdentityNumber(storage.PostedJson)?.GetValue<bool>()
        );
    }

    [Fact]
    public async Task UpsertApplicationMetadata_FromModelWithoutShowFullNationalIdentityNumber_ShouldNotSendIt()
    {
        var storage = new StorageHandler(MetadataJson(showFullNationalIdentityNumber: null));
        AltinnStorageAppMetadataClient client = CreateClient(storage);

        ApplicationMetadata applicationMetadata = await client.GetApplicationMetadataAsync(
            AltinnRepoContext.FromOrgRepo(Org, App),
            Environment
        );
        await client.UpsertApplicationMetadata(Org, App, applicationMetadata, Environment);

        Assert.NotNull(storage.PostedJson);
        Assert.Null(FindShowFullNationalIdentityNumber(storage.PostedJson));
    }

    private static string MetadataJson(bool? showFullNationalIdentityNumber)
    {
        var metadata = new JsonObject { ["id"] = $"{Org}/{App}", ["org"] = Org };
        if (showFullNationalIdentityNumber is bool value)
        {
            metadata[ShowFullNationalIdentityNumberKey] = value;
        }

        return metadata.ToJsonString();
    }

    // Storage binds the body case-insensitively, so the key counts in either casing.
    private static JsonNode FindShowFullNationalIdentityNumber(string json) =>
        JsonNode
            .Parse(json)
            .AsObject()
            .FirstOrDefault(property =>
                string.Equals(property.Key, ShowFullNationalIdentityNumberKey, StringComparison.OrdinalIgnoreCase)
            )
            .Value;

    private static AltinnStorageAppMetadataClient CreateClient(StorageHandler storage)
    {
        var environmentsService = new Mock<IEnvironmentsService>();
        environmentsService
            .Setup(service => service.CreatePlatformUri(Environment))
            .ReturnsAsync(new Uri("https://platform.tt02.altinn.no/"));
        return new AltinnStorageAppMetadataClient(
            new HttpClient(storage),
            environmentsService.Object,
            new PlatformSettings { ApiStorageApplicationUri = "storage/api/v1/applications/" },
            NullLogger<AltinnStorageAppMetadataClient>.Instance
        );
    }

    private sealed class StorageHandler(string storedJson = "{}") : HttpMessageHandler
    {
        public string PostedJson { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            if (request.Method == HttpMethod.Post)
            {
                PostedJson = await request.Content.ReadAsStringAsync(cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(storedJson, Encoding.UTF8, "application/json"),
            };
        }
    }
}
