using System.Net;
using System.Text;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Infrastructure.Clients.Storage;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Moq;
using Moq.Protected;
using Newtonsoft.Json;

namespace Altinn.App.PlatformServices.Tests.Implementation;

public sealed class InstanceClientTests : IDisposable
{
    private readonly Mock<IOptionsMonitor<PlatformSettings>> _platformSettingsOptions;
    private readonly Mock<HttpMessageHandler> _handlerMock = new(MockBehavior.Strict);
    private readonly Mock<IAuthenticationTokenResolver> _authenticationTokenResolver = new(MockBehavior.Strict);
    private readonly Mock<ILogger<InstanceClient>> _logger;
    private readonly TelemetrySink _telemetry;

    public InstanceClientTests()
    {
        _platformSettingsOptions = new Mock<IOptionsMonitor<PlatformSettings>>();
        _logger = new Mock<ILogger<InstanceClient>>();
        _telemetry = new TelemetrySink();
    }

    private InstanceClient CreateTarget(HttpClient httpClient)
    {
        return new InstanceClient(
            _platformSettingsOptions.Object,
            _logger.Object,
            _authenticationTokenResolver.Object,
            httpClient,
            _telemetry.Object
        );
    }

    [Fact]
    public async Task AddCompleteConfirmation_SuccessfulCallToStorage()
    {
        // Arrange
        Instance instance = new Instance
        {
            CompleteConfirmations = new List<CompleteConfirmation>
            {
                new CompleteConfirmation { StakeholderId = "test" },
            },
        };

        HttpResponseMessage httpResponseMessage = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(JsonConvert.SerializeObject(instance), Encoding.UTF8, "application/json"),
        };

        InitializeMocks([httpResponseMessage], ["complete"]);

        HttpClient httpClient = new HttpClient(_handlerMock.Object);

        InstanceClient target = CreateTarget(httpClient);

        // Act
        await target.AddCompleteConfirmation(1337, Guid.NewGuid());

        // Assert
        _handlerMock.VerifyAll();

        await Verify(_telemetry.GetSnapshot());
    }

    [Fact]
    public async Task AddCompleteConfirmation_StorageReturnsNonSuccess_ThrowsPlatformHttpException()
    {
        // Arrange
        HttpResponseMessage httpResponseMessage = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.Forbidden,
            Content = new StringContent("Error message", Encoding.UTF8, "application/json"),
        };

        InitializeMocks([httpResponseMessage], ["complete"]);

        HttpClient httpClient = new HttpClient(_handlerMock.Object);

        InstanceClient target = CreateTarget(httpClient);

        PlatformHttpException? actualException = null;

        // Act
        try
        {
            await target.AddCompleteConfirmation(1337, Guid.NewGuid());
        }
        catch (PlatformHttpException e)
        {
            actualException = e;
        }

        // Assert
        _handlerMock.VerifyAll();

        Assert.NotNull(actualException);
    }

    [Fact]
    public async Task GetInstanceWithStorageMetadata_ParsesVersionHeaders()
    {
        // Arrange
        Instance instance = new Instance { Id = $"{1337}/{Guid.NewGuid()}" };
        HttpResponseMessage httpResponseMessage = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(JsonConvert.SerializeObject(instance), Encoding.UTF8, "application/json"),
        };
        httpResponseMessage.Headers.Add("Instance-Version", "17");
        httpResponseMessage.Headers.Add("Process-State-Version", "9");

        InitializeMocks([httpResponseMessage], ["instances/1337"]);
        HttpClient httpClient = new HttpClient(_handlerMock.Object);
        InstanceClient target = CreateTarget(httpClient);

        // Act
        InstanceWithStorageMetadata result = await target.GetInstanceWithStorageMetadata(
            "app",
            "org",
            1337,
            Guid.NewGuid()
        );

        // Assert
        Assert.Equal(17, result.Metadata.InstanceVersion);
        Assert.Equal(9, result.Metadata.ProcessStateVersion);
        Assert.Equal(instance.Id, result.Instance.Id);
        _handlerMock.VerifyAll();
    }

    [Fact]
    public async Task CreateInstanceWithStorageMetadata_ReturnsCreatedInstanceAndVersions_WithSingleRequest()
    {
        // Arrange
        const string org = "ttd";
        const string app = "metadata-app";
        Guid instanceGuid = Guid.NewGuid();
        var instanceTemplate = new Instance { InstanceOwner = new InstanceOwner { PartyId = "1337" } };
        var createdInstance = new Instance
        {
            Id = $"1337/{instanceGuid}",
            AppId = $"{org}/{app}",
            Org = org,
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
        };
        HttpResponseMessage httpResponseMessage = new()
        {
            StatusCode = HttpStatusCode.Created,
            Content = new StringContent(
                JsonConvert.SerializeObject(createdInstance),
                Encoding.UTF8,
                "application/json"
            ),
        };
        httpResponseMessage.Headers.Add("Instance-Version", "17");
        httpResponseMessage.Headers.Add("Process-State-Version", "9");

        InitializeMocks([httpResponseMessage], [$"instances?appId={org}/{app}"]);
        HttpClient httpClient = new(_handlerMock.Object);
        InstanceClient target = CreateTarget(httpClient);

        // Act
        InstanceWithStorageMetadata result = await target.CreateInstanceWithStorageMetadata(org, app, instanceTemplate);

        // Assert
        Assert.Equal(createdInstance.Id, result.Instance.Id);
        Assert.Equal(createdInstance.AppId, result.Instance.AppId);
        Assert.Equal(17, result.Metadata.InstanceVersion);
        Assert.Equal(9, result.Metadata.ProcessStateVersion);
        VerifySingleRequest(HttpMethod.Post, new Uri($"http://localhost/instances?appId={org}/{app}"));
        _handlerMock.VerifyAll();
    }

    [Fact]
    public async Task GetInstanceWithStorageMetadata_Instance_RoutesIdentifiersAndReturnsVersions_WithSingleRequest()
    {
        // Arrange
        const string org = "ttd";
        const string app = "metadata-app";
        const int instanceOwnerPartyId = 1337;
        Guid instanceGuid = Guid.NewGuid();
        var instance = new Instance
        {
            Id = $"{instanceOwnerPartyId}/{instanceGuid}",
            AppId = $"{org}/{app}",
            Org = org,
            InstanceOwner = new InstanceOwner { PartyId = instanceOwnerPartyId.ToString() },
        };
        var fetchedInstance = new Instance
        {
            Id = instance.Id,
            AppId = instance.AppId,
            Org = instance.Org,
            InstanceOwner = instance.InstanceOwner,
        };
        HttpResponseMessage httpResponseMessage = new()
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(
                JsonConvert.SerializeObject(fetchedInstance),
                Encoding.UTF8,
                "application/json"
            ),
        };
        httpResponseMessage.Headers.Add("Instance-Version", "23");
        httpResponseMessage.Headers.Add("Process-State-Version", "11");

        string requestPath = $"instances/{instanceOwnerPartyId}/{instanceGuid}";
        InitializeMocks([httpResponseMessage], [requestPath]);
        HttpClient httpClient = new(_handlerMock.Object);
        InstanceClient target = CreateTarget(httpClient);

        // Act
        InstanceWithStorageMetadata result = await target.GetInstanceWithStorageMetadata(instance);

        // Assert
        Assert.Equal(fetchedInstance.Id, result.Instance.Id);
        Assert.Equal(fetchedInstance.AppId, result.Instance.AppId);
        Assert.Equal(23, result.Metadata.InstanceVersion);
        Assert.Equal(11, result.Metadata.ProcessStateVersion);
        VerifySingleRequest(HttpMethod.Get, new Uri($"http://localhost/{requestPath}"));
        _handlerMock.VerifyAll();
    }

    [Fact]
    public async Task UpdatePresentationTextsWithStorageMetadata_SendsProcessPreconditionWithoutInstancePrecondition()
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();
        int instanceOwnerId = 1337;
        Instance instance = new Instance
        {
            InstanceOwner = new InstanceOwner { PartyId = instanceOwnerId.ToString() },
            Id = $"{instanceOwnerId}/{instanceGuid}",
        };
        HttpResponseMessage httpResponseMessage = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(JsonConvert.SerializeObject(instance), Encoding.UTF8, "application/json"),
        };

        InitializeMocks([httpResponseMessage], ["presentationtexts"]);
        HttpClient httpClient = new HttpClient(_handlerMock.Object);
        InstanceClient target = CreateTarget(httpClient);

        // Act
        await target.UpdatePresentationTextsWithStorageMetadata(
            instanceOwnerId,
            instanceGuid,
            new PresentationTexts(),
            preconditions: new StorageWritePreconditions(ProcessStateVersion: 7)
        );

        // Assert
        _handlerMock
            .Protected()
            .Verify(
                "SendAsync",
                Times.Once(),
                ItExpr.Is<HttpRequestMessage>(request =>
                    HasHeaderValue(request, "If-Process-State-Version-Match", "7")
                    && !request.Headers.Contains(StoragePreconditionHeaders.IfInstanceVersionMatchHeaderName)
                ),
                ItExpr.IsAny<CancellationToken>()
            );
        _handlerMock.VerifyAll();
    }

    [Fact]
    public async Task UpdateDataValuesWithStorageMetadata_SendsProcessPreconditionWithoutInstancePrecondition()
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();
        int instanceOwnerId = 1337;
        Instance instance = new Instance
        {
            InstanceOwner = new InstanceOwner { PartyId = instanceOwnerId.ToString() },
            Id = $"{instanceOwnerId}/{instanceGuid}",
        };
        HttpResponseMessage httpResponseMessage = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(JsonConvert.SerializeObject(instance), Encoding.UTF8, "application/json"),
        };

        InitializeMocks([httpResponseMessage], ["datavalues"]);
        HttpClient httpClient = new HttpClient(_handlerMock.Object);
        InstanceClient target = CreateTarget(httpClient);

        // Act
        await target.UpdateDataValuesWithStorageMetadata(
            instanceOwnerId,
            instanceGuid,
            new DataValues { Values = new Dictionary<string, string> { ["key"] = "value" } },
            preconditions: new StorageWritePreconditions(ProcessStateVersion: 8)
        );

        // Assert
        _handlerMock
            .Protected()
            .Verify(
                "SendAsync",
                Times.Once(),
                ItExpr.Is<HttpRequestMessage>(request =>
                    HasHeaderValue(request, "If-Process-State-Version-Match", "8")
                    && !request.Headers.Contains(StoragePreconditionHeaders.IfInstanceVersionMatchHeaderName)
                ),
                ItExpr.IsAny<CancellationToken>()
            );
        _handlerMock.VerifyAll();
    }

    [Fact]
    public async Task UpdateProcessAndEvents_Logs_No_National_Identity_Number_From_The_Events()
    {
        // Arrange
        const string nationalIdentityNumber = "01017512345";
        Guid instanceGuid = Guid.NewGuid();
        Instance instance = new Instance
        {
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            Id = $"1337/{instanceGuid}",
            Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = "Task_2" } },
        };
        InstanceEvent instanceEvent = new InstanceEvent
        {
            EventType = "process_EndTask",
            User = new PlatformUser { UserId = 1337, NationalIdentityNumber = nationalIdentityNumber },
        };
        HttpResponseMessage httpResponseMessage = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(JsonConvert.SerializeObject(instance), Encoding.UTF8, "application/json"),
        };

        InitializeMocks([httpResponseMessage], ["process/instanceandevents"]);
        InstanceClient target = CreateTarget(new HttpClient(_handlerMock.Object));

        // Act
        await target.UpdateProcessAndEvents(instance, [instanceEvent]);

        // Assert
        _logger.Verify(
            logger =>
                logger.Log(
                    It.IsAny<LogLevel>(),
                    It.IsAny<EventId>(),
                    It.Is<It.IsAnyType>(
                        (state, _) => state.ToString()!.Contains(nationalIdentityNumber, StringComparison.Ordinal)
                    ),
                    It.IsAny<Exception>(),
                    It.IsAny<Func<It.IsAnyType, Exception?, string>>()
                ),
            Times.Never()
        );
    }

    [Fact]
    public async Task UpdateProcessAndEventsWithStorageMetadata_SendsInstanceAndProcessPreconditions()
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();
        int instanceOwnerId = 1337;
        Instance instance = new Instance
        {
            InstanceOwner = new InstanceOwner { PartyId = instanceOwnerId.ToString() },
            Id = $"{instanceOwnerId}/{instanceGuid}",
            Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = "Task_2" } },
        };
        HttpResponseMessage httpResponseMessage = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(JsonConvert.SerializeObject(instance), Encoding.UTF8, "application/json"),
        };
        httpResponseMessage.Headers.Add("Instance-Version", "13");
        httpResponseMessage.Headers.Add("Process-State-Version", "9");

        InitializeMocks([httpResponseMessage], ["process/instanceandevents"]);
        HttpClient httpClient = new HttpClient(_handlerMock.Object);
        InstanceClient target = CreateTarget(httpClient);

        // Act
        InstanceWithStorageMetadata result = await target.UpdateProcessAndEventsWithStorageMetadata(
            instance,
            [],
            preconditions: new StorageWritePreconditions(ProcessStateVersion: 8, InstanceVersion: 12)
        );

        // Assert
        Assert.Equal(13, result.Metadata.InstanceVersion);
        Assert.Equal(9, result.Metadata.ProcessStateVersion);
        _handlerMock
            .Protected()
            .Verify(
                "SendAsync",
                Times.Once(),
                ItExpr.Is<HttpRequestMessage>(request =>
                    HasHeaderValue(request, "If-Instance-Version-Match", "12")
                    && HasHeaderValue(request, "If-Process-State-Version-Match", "8")
                ),
                ItExpr.IsAny<CancellationToken>()
            );
        _handlerMock.VerifyAll();
    }

    [Fact]
    public async Task UpdateReadStatus_StorageReturnsNonSuccess_LogsErrorAppContinues()
    {
        // Arrange
        HttpResponseMessage httpResponseMessage = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.Forbidden,
            Content = new StringContent("Error message", Encoding.UTF8, "application/json"),
        };

        InitializeMocks([httpResponseMessage], ["read"]);

        HttpClient httpClient = new HttpClient(_handlerMock.Object);

        InstanceClient target = CreateTarget(httpClient);

        PlatformHttpException? actualException = null;

        // Act
        try
        {
            await target.UpdateReadStatus(1337, Guid.NewGuid(), "read");
        }
        catch (PlatformHttpException e)
        {
            actualException = e;
        }

        // Assert
        _handlerMock.VerifyAll();

        Assert.Null(actualException);
    }

    [Fact]
    public async Task UpdateReadStatus_StorageReturnsSuccess()
    {
        // Arrange
        Instance expected = new Instance { Status = new InstanceStatus { ReadStatus = ReadStatus.Read } };

        HttpResponseMessage httpResponseMessage = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(JsonConvert.SerializeObject(expected), Encoding.UTF8, "application/json"),
        };

        InitializeMocks([httpResponseMessage], ["read"]);

        HttpClient httpClient = new HttpClient(_handlerMock.Object);

        InstanceClient target = CreateTarget(httpClient);

        // Act
        Instance actual = await target.UpdateReadStatus(1337, Guid.NewGuid(), "read");

        // Assert
        Assert.Equal(expected.Status.ReadStatus, actual.Status.ReadStatus);
        _handlerMock.VerifyAll();
    }

    [Fact]
    public async Task UpdateSubtatus_StorageReturnsSuccess()
    {
        // Arrange
        Instance expected = new Instance
        {
            Status = new InstanceStatus
            {
                Substatus = new Substatus { Label = "Substatus.Label", Description = "Substatus.Description" },
            },
        };

        HttpResponseMessage httpResponseMessage = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(JsonConvert.SerializeObject(expected), Encoding.UTF8, "application/json"),
        };

        InitializeMocks([httpResponseMessage], ["substatus"]);

        HttpClient httpClient = new HttpClient(_handlerMock.Object);

        InstanceClient target = CreateTarget(httpClient);

        // Act
        Instance actual = await target.UpdateSubstatus(
            1337,
            Guid.NewGuid(),
            new Substatus { Label = "Substatus.Label", Description = "Substatus.Description" }
        );

        // Assert
        Assert.Equal(expected.Status.Substatus.Label, actual.Status.Substatus.Label);
        Assert.Equal(expected.Status.Substatus.Description, actual.Status.Substatus.Description);
        _handlerMock.VerifyAll();
    }

    [Fact]
    public async Task UpdateSubtatus_StorageReturnsNonSuccess_ThrowsPlatformHttpException()
    {
        // Arrange
        HttpResponseMessage httpResponseMessage = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.Forbidden,
            Content = new StringContent("Error message", Encoding.UTF8, "application/json"),
        };

        InitializeMocks([httpResponseMessage], ["substatus"]);

        HttpClient httpClient = new HttpClient(_handlerMock.Object);

        InstanceClient target = CreateTarget(httpClient);

        PlatformHttpException? actualException = null;

        // Act
        try
        {
            await target.UpdateSubstatus(1337, Guid.NewGuid(), new Substatus());
        }
        catch (PlatformHttpException e)
        {
            actualException = e;
        }

        // Assert
        _handlerMock.VerifyAll();

        Assert.NotNull(actualException);
    }

    [Fact]
    public async Task DeleteInstance_StorageReturnsSuccess()
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();
        string instanceOwnerId = "1337";

        Instance expected = new Instance
        {
            InstanceOwner = new InstanceOwner { PartyId = instanceOwnerId },
            Id = $"{instanceOwnerId}/{instanceGuid}",
        };

        HttpResponseMessage httpResponseMessage = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(JsonConvert.SerializeObject(expected), Encoding.UTF8, "application/json"),
        };

        InitializeMocks([httpResponseMessage], ["1337"]);

        HttpClient httpClient = new HttpClient(_handlerMock.Object);

        InstanceClient target = CreateTarget(httpClient);

        // Act
        Instance actual = await target.DeleteInstance(1337, Guid.NewGuid(), false);

        // Assert
        Assert.Equal("1337", actual.InstanceOwner.PartyId);
        _handlerMock.VerifyAll();
    }

    [Fact]
    public async Task DeleteInstance_StorageReturnsNonSuccess_ThrowsPlatformHttpException()
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();

        HttpResponseMessage httpResponseMessage = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.Forbidden,
            Content = new StringContent("Error message", Encoding.UTF8, "application/json"),
        };

        InitializeMocks([httpResponseMessage], ["1337"]);

        HttpClient httpClient = new HttpClient(_handlerMock.Object);

        InstanceClient target = CreateTarget(httpClient);

        PlatformHttpException? actualException = null;

        // Act
        try
        {
            await target.DeleteInstance(1337, instanceGuid, false);
        }
        catch (PlatformHttpException e)
        {
            actualException = e;
        }

        // Assert
        _handlerMock.VerifyAll();

        Assert.NotNull(actualException);
    }

    [Fact]
    public async Task UpdatePresentationTexts_StorageReturnsNonSuccess_ThrowsPlatformHttpException()
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();

        HttpResponseMessage httpResponseMessage = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.Forbidden,
            Content = new StringContent("Error message", Encoding.UTF8, "application/json"),
        };

        InitializeMocks([httpResponseMessage], ["1337"]);

        HttpClient httpClient = new HttpClient(_handlerMock.Object);

        InstanceClient target = CreateTarget(httpClient);

        PlatformHttpException? actualException = null;

        // Act
        try
        {
            await target.UpdatePresentationTexts(1337, instanceGuid, new PresentationTexts());
        }
        catch (PlatformHttpException e)
        {
            actualException = e;
        }

        // Assert
        _handlerMock.VerifyAll();

        Assert.NotNull(actualException);
    }

    [Fact]
    public async Task UpdatePresentationTexts_SuccessfulCallToStorage()
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();
        int instanceOwnerId = 1337;

        Instance expected = new Instance
        {
            InstanceOwner = new InstanceOwner { PartyId = instanceOwnerId.ToString() },
            Id = $"{instanceOwnerId}/{instanceGuid}",
        };

        HttpResponseMessage httpResponseMessage = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(JsonConvert.SerializeObject(expected), Encoding.UTF8, "application/json"),
        };

        InitializeMocks([httpResponseMessage], ["presentationtexts"]);

        HttpClient httpClient = new HttpClient(_handlerMock.Object);

        InstanceClient target = CreateTarget(httpClient);

        // Act
        await target.UpdatePresentationTexts(instanceOwnerId, instanceGuid, new PresentationTexts());

        // Assert
        _handlerMock.VerifyAll();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task UpdateDataValues_WithFullInstance_SuccessfullyCallsStorage(int methodVerion)
    {
        Guid instanceGuid = Guid.NewGuid();
        int instanceOwnerId = 1337;

        Instance instance = new Instance
        {
            InstanceOwner = new InstanceOwner { PartyId = instanceOwnerId.ToString() },
            Id = $"{instanceOwnerId}/{instanceGuid}",
        };

        using HttpResponseMessage httpResponseMessage = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(JsonConvert.SerializeObject(instance), Encoding.UTF8, "application/json"),
        };

        InitializeMocks([httpResponseMessage], ["datavalues"]);

        HttpClient httpClient = new HttpClient(_handlerMock.Object);

        IInstanceClient target = new InstanceClient(
            _platformSettingsOptions.Object,
            _logger.Object,
            _authenticationTokenResolver.Object,
            httpClient,
            _telemetry.Object
        );

        // Act
        switch (methodVerion)
        {
            case 1:
                await target.UpdateDataValues(
                    instanceOwnerId,
                    instanceGuid,
                    new DataValues() { Values = new() { { "key", "value" } } },
                    authenticationMethod: null,
                    CancellationToken.None
                );
                break;
            case 2:
                await target.UpdateDataValue(
                    instance,
                    "key",
                    "value",
                    authenticationMethod: null,
                    CancellationToken.None
                );
                break;
            case 3:
                await target.UpdateDataValues(
                    instance,
                    new() { { "key", "value" } },
                    authenticationMethod: null,
                    CancellationToken.None
                );
                break;
        }

        // Assert
        var url = new Uri($"http://localhost/instances/{instanceOwnerId}/{instanceGuid}/datavalues");
        _handlerMock
            .Protected()
            .Verify(
                "SendAsync",
                Times.Once(),
                ItExpr.Is<HttpRequestMessage>(request => request.Method == HttpMethod.Put && request.RequestUri == url),
                ItExpr.IsAny<CancellationToken>()
            );
    }

    [Fact]
    public async Task QueryInstances_QueryResponseContainsNext()
    {
        // Arrange
        QueryResponse<Instance> queryResponse1 = new()
        {
            Count = 1,
            Instances = new List<Instance> { new Instance { Id = $"{1337}/{Guid.NewGuid()}" } },
            Next =
                "https://platform.altinn.no/storage/api/instances?appId=ttd%2Fapps-test&instanceOwner.partyId=1337&status.isArchived=false&status.isSoftDeleted=false&continuationtoken=abcd",
        };

        QueryResponse<Instance> queryResponse2 = new()
        {
            Count = 1,
            Instances = new List<Instance> { new Instance { Id = $"{1337}/{Guid.NewGuid()}" } },
        };

        string urlPart1 =
            "instances?appId=ttd%2Fapps-test&instanceOwner.partyId=1337&status.isArchived=false&status.isSoftDeleted=false";
        // Storage's address for the next page keeps its path and query, and goes to the Storage endpoint the app was
        // given rather than to Storage's own host.
        string urlPart2 =
            "http://localhost/storage/api/instances?appId=ttd%2Fapps-test&instanceOwner.partyId=1337&status.isArchived=false&status.isSoftDeleted=false&continuationtoken=abcd";

        HttpResponseMessage httpResponseMessage1 = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(JsonConvert.SerializeObject(queryResponse1), Encoding.UTF8, "application/json"),
        };

        HttpResponseMessage httpResponseMessage2 = new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(JsonConvert.SerializeObject(queryResponse2), Encoding.UTF8, "application/json"),
        };

        InitializeMocks([httpResponseMessage1, httpResponseMessage2], [urlPart1, urlPart2]);

        HttpClient httpClient = new HttpClient(_handlerMock.Object);

        InstanceClient target = CreateTarget(httpClient);

        Dictionary<string, StringValues> queryParams = new()
        {
            { "appId", $"ttd/apps-test" },
            { "instanceOwner.partyId", "1337" },
            { "status.isArchived", "false" },
            { "status.isSoftDeleted", "false" },
        };

        // Act
        List<Instance> instances = await target.GetInstances(queryParams);

        // Assert
        Assert.Equal(2, instances.Count);
        _handlerMock.VerifyAll();
        _handlerMock
            .Protected()
            .Verify(
                "SendAsync",
                Times.Never(),
                ItExpr.Is<HttpRequestMessage>(request => request.RequestUri!.Host == "platform.altinn.no"),
                ItExpr.IsAny<CancellationToken>()
            );
    }

    private static string CreateDummyJwt()
    {
        static string B64Url(string s) =>
            Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var header = B64Url("{\"alg\":\"none\",\"typ\":\"JWT\"}");
        var payload = B64Url("{\"sub\":\"123\",\"name\":\"dummy\"}");
        var sig = B64Url("sig");
        return $"{header}.{payload}.{sig}";
    }

    private static bool HasHeaderValue(HttpRequestMessage request, string headerName, string expectedValue) =>
        request.Headers.TryGetValues(headerName, out IEnumerable<string>? values)
        && values.SingleOrDefault() == expectedValue;

    private void VerifySingleRequest(HttpMethod method, Uri requestUri) =>
        _handlerMock
            .Protected()
            .Verify(
                "SendAsync",
                Times.Once(),
                ItExpr.Is<HttpRequestMessage>(request => request.Method == method && request.RequestUri == requestUri),
                ItExpr.IsAny<CancellationToken>()
            );

    private void InitializeMocks(HttpResponseMessage[] httpResponseMessages, string[] urlPart)
    {
        PlatformSettings platformSettings = TestRuntimeConfiguration.Fill(
            new PlatformSettings { ApiStorageEndpoint = "http://localhost/", SubscriptionKey = "key" }
        );
        _platformSettingsOptions.Setup(s => s.CurrentValue).Returns(platformSettings);

        _authenticationTokenResolver
            .Setup(s => s.GetAccessToken(It.IsAny<AuthenticationMethod>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(JwtToken.Parse(CreateDummyJwt()));

        if (httpResponseMessages.Length == 2)
        {
            _handlerMock
                .Protected()
                .SetupSequence<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(p =>
                        (p.RequestUri!.ToString().Contains(urlPart[0]) || p.RequestUri.ToString().Contains(urlPart[1]))
                        && !p.Headers.Contains("Altinn-Storage-Lock-Token")
                    ),
                    ItExpr.IsAny<CancellationToken>()
                )
                .ReturnsAsync(httpResponseMessages[0])
                .ReturnsAsync(httpResponseMessages[1]);
        }
        else
        {
            _handlerMock
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(p =>
                        p.RequestUri!.ToString().Contains(urlPart[0])
                        && !p.Headers.Contains("Altinn-Storage-Lock-Token")
                    ),
                    ItExpr.IsAny<CancellationToken>()
                )
                .ReturnsAsync(httpResponseMessages[0])
                .Verifiable();
        }
    }

    public void Dispose()
    {
        _telemetry.Dispose();
    }
}
