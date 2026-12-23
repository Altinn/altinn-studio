using System.Net;
using System.Xml.Serialization;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Tests.Common.Fixtures;
using Altinn.App.Tests.Common.Utils;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Altinn.App.Core.Tests.Infrastructure.Clients.Storage;

public class DataClientTestsXmlJson
{
    private const string Org = "org";
    private const string App = "app";
    private const int InstanceOwnerPartyId = 123456;
    private static readonly Guid _instanceId = Guid.Parse("a467c267-2122-41a4-b78a-ae6f94aa7ff7");

    private readonly MockedServiceCollection _mockedServiceCollection = new();
    private readonly Instance _instance;

    public DataClientTestsXmlJson(ITestOutputHelper outputHelper)
    {
        _mockedServiceCollection.OutputHelper = outputHelper;

        _mockedServiceCollection.AddDataType<TestDataJson>(
            dataTypeId: "jsonDataType",
            allowedContentTypes: ["application/json"]
        );
        _mockedServiceCollection.AddDataType<TestDataXml>(
            dataTypeId: "xmlDataType",
            allowedContentTypes: ["application/xml"]
        );
        _mockedServiceCollection.AddDataType<TestDataXmlJson>(
            dataTypeId: "xmlDefaultDataType",
            allowedContentTypes: ["application/xml", "application/json"]
        );
        _mockedServiceCollection.AddDataType<TestDataJsonXml>(
            dataTypeId: "jsonDefaultDataType",
            allowedContentTypes: ["application/json", "application/xml"]
        );
        _instance = new Instance
        {
            Id = $"{InstanceOwnerPartyId}/{_instanceId}",
            Org = Org,
            AppId = $"{Org}/{App}",
            InstanceOwner = new InstanceOwner { PartyId = InstanceOwnerPartyId.ToString() },
            Data = [],
        };
        _mockedServiceCollection.Storage.AddInstance(_instance);
    }

    public static TheoryData<string, string> DataTypes =>
        new()
        {
            { "jsonDataType", "application/json" },
            { "xmlDataType", "application/xml" },
            { "xmlDefaultDataType", "application/xml" },
            { "jsonDefaultDataType", "application/json" },
        };

    [Theory]
    [MemberData(nameof(DataTypes))]
    public async Task TestInsertFormData(string dataType, string requestContentType)
    {
        TestData data = GetDataForType(dataType);
        await using var serviceProvider = _mockedServiceCollection.BuildServiceProvider();
        var dataClient = serviceProvider.GetRequiredService<IDataClient>();

        var elementNew = await dataClient.InsertFormData(
            _instance,
            dataType,
            data,
            authenticationMethod: null,
            CancellationToken.None
        );

        Assert.Equal(dataType, elementNew.DataType);
        Assert.Equal(requestContentType, elementNew.ContentType);

        Assert.Single(_mockedServiceCollection.Storage.RequestsResponses);
        Assert.All(
            _mockedServiceCollection.Storage.RequestsResponses,
            requestResponse =>
            {
                Assert.Equal(HttpMethod.Post, requestResponse.RequestMethod);
                Assert.Equal(
                    $"/storage/api/v1/instances/{InstanceOwnerPartyId}/{_instanceId}/data?dataType={dataType}",
                    requestResponse.RequestUrl?.PathAndQuery
                );
                Assert.Equal(
                    requestContentType,
                    requestResponse.RequestContentHeaders?.GetValues("Content-Type").Single()
                );
                if (requestContentType == "application/json")
                {
                    Assert.Equal("""{"name":"ivar","age":36}""", requestResponse.RequestBody);
                }
                else if (requestContentType == "application/xml")
                {
                    Assert.Equal(
                        """
                        <?xml version="1.0" encoding="utf-8"?>
                        <TestData xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
                            <Name>ivar</Name>
                            <Age>36</Age>
                        </TestData>
                        """.Replace("\r\n", "", StringComparison.Ordinal).Replace(
                            "\n",
                            "",
                            StringComparison.Ordinal
                        ).Replace("  ", "", StringComparison.Ordinal),
                        requestResponse.RequestBody
                    );
                }
            }
        );

        _mockedServiceCollection.VerifyMocks();
    }

    [Theory]
    [MemberData(nameof(DataTypes))]
    public async Task TestUpdateFormData(string dataType, string requestContentType)
    {
        TestData data = GetDataForType(dataType);
        var oldElement = _mockedServiceCollection.Storage.AddData(_instance, dataType, requestContentType, []);

        await using var serviceProvider = _mockedServiceCollection.BuildServiceProvider();
        var dataClient = serviceProvider.GetRequiredService<IDataClient>();

        var updatedElement = await dataClient.UpdateFormData(
            _instance,
            data,
            oldElement,
            authenticationMethod: null,
            CancellationToken.None
        );
        Assert.Equal(dataType, updatedElement.DataType);
        Assert.Equal(requestContentType, updatedElement.ContentType);
        Assert.Equal(oldElement.Id, updatedElement.Id);
        var request = Assert.Single(_mockedServiceCollection.Storage.RequestsResponses);
        Assert.Equal(HttpMethod.Put, request.RequestMethod);
        Assert.Equal(
            $"/storage/api/v1/instances/{InstanceOwnerPartyId}/{_instanceId}/data/{oldElement.Id}",
            request.RequestUrl?.PathAndQuery
        );
        Assert.Equal(requestContentType, request.RequestContentHeaders?.GetValues("Content-Type").Single());
        if (requestContentType == "application/json")
        {
            Assert.Equal("""{"name":"ivar","age":36}""", request.RequestBody);
        }
        else if (requestContentType == "application/xml")
        {
            Assert.Equal(
                """
                <?xml version="1.0" encoding="utf-8"?>
                <TestData xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
                    <Name>ivar</Name>
                    <Age>36</Age>
                </TestData>
                """.Replace("\r\n", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal).Replace(
                    "  ",
                    "",
                    StringComparison.Ordinal
                ),
                request.RequestBody
            );
        }

        _mockedServiceCollection.VerifyMocks();
    }

    [Theory]
    [MemberData(nameof(DataTypes))]
    public async Task TestGetFormData(string dataType, string storedContentType)
    {
        TestData data = GetDataForType(dataType);
        await using var serviceProvider = _mockedServiceCollection.BuildServiceProvider();
        var serializationService = serviceProvider.GetRequiredService<ModelSerializationService>();
        _mockedServiceCollection.Storage.AddData(
            _instance,
            dataType,
            storedContentType,
            storedContentType switch
            {
                "application/json" => serializationService.SerializeToJson(data).ToArray(),
                "application/xml" => serializationService.SerializeModelToXml(data).ToArray(),
                _ => throw new NotSupportedException($"Content type {storedContentType} not supported"),
            }
        );
        var element = _instance.Data.First(d => d.DataType == dataType);
        Assert.NotNull(element);

        var dataClient = serviceProvider.GetRequiredService<IDataClient>();

        var retrievedData = await dataClient.GetFormData(
            _instance,
            element,
            authenticationMethod: null,
            CancellationToken.None
        );
        Assert.Equivalent(data, retrievedData);

        _mockedServiceCollection.VerifyMocks();
    }

    [Fact]
    public async Task IDataClientGet_ThrowsPlatformException()
    {
        var wrongElementId = Guid.NewGuid();
        var wrongInstanceId = Guid.NewGuid();
        var wrongDataElement = new DataElement()
        {
            Id = wrongElementId.ToString(),
            InstanceGuid = wrongInstanceId.ToString(),
            DataType = "jsonDataType",
            ContentType = "application/json",
        };
        await using var serviceProvider = _mockedServiceCollection.BuildServiceProvider();
        var dataClient = serviceProvider.GetRequiredService<IDataClient>();

        // Test GetFromData method with non existing data id
        await Assert.ThrowsAsync<PlatformHttpException>(() =>
            dataClient.GetFormData(_instance, wrongDataElement, authenticationMethod: null, CancellationToken.None)
        );

        await Assert.ThrowsAsync<PlatformHttpException>(() =>
            dataClient.GetFormData<TestData>(_instance, wrongDataElement)
        );

        Assert.All(
            _mockedServiceCollection.Storage.RequestsResponses,
            requestResponse =>
            {
                Assert.Equal(HttpStatusCode.NotFound, requestResponse.ResponseStatusCode);
            }
        );
    }

    [Fact]
    public async Task IDataClientUpdate_ThrowsPlatformException()
    {
        var wrongElementId = Guid.NewGuid();
        var wrongInstanceId = Guid.NewGuid();
        await using var serviceProvider = _mockedServiceCollection.BuildServiceProvider();
        var dataClient = serviceProvider.GetRequiredService<IDataClient>();
        var wrongDataElement = new DataElement()
        {
            Id = wrongElementId.ToString(),
            InstanceGuid = _instanceId.ToString(),
            DataType = "xmlDataType",
            ContentType = "application/xml",
        };
        var wrongInstance = new Instance()
        {
            Id = $"{InstanceOwnerPartyId}/{wrongInstanceId}",
            AppId = _instance.AppId,
            Org = _instance.Org,
            InstanceOwner = _instance.InstanceOwner,
            Data = [],
        };
        await Assert.ThrowsAsync<PlatformHttpException>(() =>
            dataClient.UpdateFormData(
                _instance,
                new TestDataXml { Name = "ivar", Age = 36 },
                wrongDataElement,
                authenticationMethod: null,
                CancellationToken.None
            )
        );
        await Assert.ThrowsAsync<PlatformHttpException>(() =>
            dataClient.InsertFormData(
                wrongInstance,
                "jsonDataType",
                new TestDataJson { Name = "ivar", Age = 36 },
                authenticationMethod: null,
                CancellationToken.None
            )
        );

        await Assert.ThrowsAsync<PlatformHttpException>(() =>
            dataClient.GetDataBytes(
                InstanceOwnerPartyId,
                _instanceId,
                wrongElementId,
                authenticationMethod: null,
                CancellationToken.None
            )
        );

        _mockedServiceCollection.VerifyMocks();
    }

    // [Theory]
    // [MemberData(nameof(DataTypes))]
    // public async Task TestUpdateFormData(string dataType, string requestContentType)
    // {
    //     var dataElement = new DataElement
    //     {
    //         Id = _dataGuid.ToString(),
    //         InstanceGuid = _instanceId.ToString(),
    //         ContentType = requestContentType,
    //         DataType = dataType,
    //     };
    //     var instance = new Instance
    //     {
    //         Id = $"{InstanceOwnerPartyId}/{_instanceId}",
    //         InstanceOwner = new InstanceOwner { PartyId = InstanceOwnerPartyId.ToString() },
    //         Data = [dataElement],
    //     };

    //     _fakeResponses.Add(
    //         new FakeResponse(
    //             HttpMethod.Put,
    //             $"{ApiStorageEndpoint}instances/{InstanceOwnerPartyId}/{_instanceId}/data/{_dataGuid}",
    //             requestContentType,
    //             HttpStatusCode.OK,
    //             "application/json",
    //             JsonSerializer.Serialize(dataElement)
    //         )
    //     );
    //     // The tests share the same ClassRef, and the compatibility check will fail if any type supports json
    //     _appMetadata.DataTypes.RemoveAll(d => d.Id != dataType);

    //     await using var serviceProvider = _services.BuildServiceProvider();
    //     var dataClient = serviceProvider.GetRequiredService<IDataClient>();
    //     var element = await dataClient.UpdateFormData(instance, new TestData { Name = "ivar", Age = 36 }, dataElement);

    //     await VerifyMocks(element, dataType);
    // }

    // [Theory]
    // [MemberData(nameof(DataTypes))]
    // public async Task TestObsoleteGetFormData(string dataType, string storedContentType)
    // {
    //     var storedContent = storedContentType switch
    //     {
    //         "application/json" => """{"Name":"ivar","Age":36}""",
    //         "application/xml" => """
    //             <?xml version="1.0" encoding="utf-8" standalone="no"?>
    //             <TestData xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
    //                 <Name>ivar</Name>
    //                 <Age>36</Age>
    //             </TestData>
    //             """,
    //         _ => throw new NotSupportedException($"Content type {storedContentType} not supported"),
    //     };
    //     _fakeResponses.Add(
    //         new FakeResponse(
    //             HttpMethod.Get,
    //             $"{ApiStorageEndpoint}instances/{InstanceOwnerPartyId}/{_instanceId}/data/{_dataGuid}",
    //             null,
    //             HttpStatusCode.OK,
    //             storedContentType,
    //             storedContent
    //         )
    //     );
    //     // The tests share the same ClassRef, and the compatibility check will fail if any type supports json
    //     _appMetadata.DataTypes.RemoveAll(d => d.Id != dataType);

    //     await using var serviceProvider = _services.BuildServiceProvider();
    //     var dataClient = serviceProvider.GetRequiredService<IDataClient>();
    //     var act = async () =>
    //         await dataClient.GetFormData(_instanceId, typeof(TestData), Org, App, InstanceOwnerPartyId, _dataGuid);
    //     if (dataType == "xmlDataType")
    //     {
    //         var data = await act();
    //         var typedData = Assert.IsType<TestData>(data);
    //         Assert.Equal("ivar", typedData.Name);
    //         Assert.Equal(36, typedData.Age);
    //         await VerifyMocks(data, dataType);
    //     }
    //     else
    //     {
    //         await Assert.ThrowsAsync<InvalidOperationException>(act);
    //     }
    // }

    // [Theory]
    // [MemberData(nameof(DataTypes))]
    // public async Task TestGetFormData(string dataType, string storedContentType)
    // {
    //     var dataElement = new DataElement()
    //     {
    //         Id = _dataGuid.ToString(),
    //         InstanceGuid = _instanceId.ToString(),
    //         ContentType = storedContentType,
    //         DataType = dataType,
    //     };
    //     var instance = new Instance()
    //     {
    //         Id = $"{InstanceOwnerPartyId}/{_instanceId}",
    //         InstanceOwner = new InstanceOwner { PartyId = InstanceOwnerPartyId.ToString() },
    //         Data = [dataElement],
    //     };
    //     var storedContent = storedContentType switch
    //     {
    //         "application/json" => """{"Name":"ivar","Age":36}""",
    //         "application/xml" => """
    //             <?xml version="1.0" encoding="utf-8" standalone="no"?>
    //             <TestData xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
    //                 <Name>ivar</Name>
    //                 <Age>36</Age>
    //             </TestData>
    //             """,
    //         _ => throw new NotSupportedException($"Content type {storedContentType} not supported"),
    //     };
    //     _fakeResponses.Add(
    //         new FakeResponse(
    //             HttpMethod.Get,
    //             $"{ApiStorageEndpoint}instances/{InstanceOwnerPartyId}/{_instanceId}/data/{_dataGuid}",
    //             null,
    //             HttpStatusCode.OK,
    //             storedContentType,
    //             storedContent
    //         )
    //     );
    //     // The tests share the same ClassRef, and the compatibility check will fail if any type supports json
    //     _appMetadata.DataTypes.RemoveAll(d => d.Id != dataType);

    //     await using var serviceProvider = _services.BuildServiceProvider();
    //     var dataClient = serviceProvider.GetRequiredService<IDataClient>();
    //     var data = await dataClient.GetFormData(instance, dataElement);
    //     var typedData = Assert.IsType<TestData>(data);
    //     Assert.Equal("ivar", typedData.Name);
    //     Assert.Equal(36, typedData.Age);
    //     await VerifyMocks(data, dataType);
    // }

    // [Theory]
    // [MemberData(nameof(DataTypes))]
    // public async Task TestGetFormDataExtension(string dataType, string storedContentType)
    // {
    //     var dataElement = new DataElement()
    //     {
    //         Id = _dataGuid.ToString(),
    //         InstanceGuid = _instanceId.ToString(),
    //         ContentType = storedContentType,
    //         DataType = dataType,
    //     };
    //     var instance = new Instance()
    //     {
    //         Id = $"{InstanceOwnerPartyId}/{_instanceId}",
    //         InstanceOwner = new InstanceOwner { PartyId = InstanceOwnerPartyId.ToString() },
    //         Data = [dataElement],
    //     };
    //     var storedContent = storedContentType switch
    //     {
    //         "application/json" => """{"Name":"ivar","Age":36}""",
    //         "application/xml" => """
    //             <?xml version="1.0" encoding="utf-8" standalone="no"?>
    //             <TestData xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
    //                 <Name>ivar</Name>
    //                 <Age>36</Age>
    //             </TestData>
    //             """,
    //         _ => throw new NotSupportedException($"Content type {storedContentType} not supported"),
    //     };
    //     _fakeResponses.Add(
    //         new FakeResponse(
    //             HttpMethod.Get,
    //             $"{ApiStorageEndpoint}instances/{InstanceOwnerPartyId}/{_instanceId}/data/{_dataGuid}",
    //             null,
    //             HttpStatusCode.OK,
    //             storedContentType,
    //             storedContent
    //         )
    //     );
    //     // The tests share the same ClassRef, and the compatibility check will fail if any type supports json
    //     _appMetadata.DataTypes.RemoveAll(d => d.Id != dataType);

    //     await using var serviceProvider = _services.BuildServiceProvider();
    //     var dataClient = serviceProvider.GetRequiredService<IDataClient>();
    //     TestData typedData = await dataClient.GetFormData<TestData>(instance, dataElement);
    //     Assert.Equal("ivar", typedData.Name);
    //     Assert.Equal(36, typedData.Age);

    //     // Get code coverage on invalid cast
    //     await Assert.ThrowsAsync<InvalidCastException>(async () =>
    //         await dataClient.GetFormData<DataClientTestsDataTypes>(instance, dataElement)
    //     );
    //     await VerifyMocks(typedData, dataType);
    // }

    // [Fact]
    // public async Task TestGetBinaryData_AllVariants()
    // {
    //     var content = "binary-content";
    //     _fakeResponses.Add(
    //         new(
    //             HttpMethod.Get,
    //             $"{ApiStorageEndpoint}instances/{InstanceOwnerPartyId}/{_instanceId}/data/{_dataGuid}",
    //             null,
    //             HttpStatusCode.OK,
    //             "application/octet-stream",
    //             content
    //         )
    //     );
    //     await using var serviceProvider = _services.BuildServiceProvider();
    //     var dataClient = serviceProvider.GetRequiredService<IDataClient>();

    //     // Test Obsolete byte[] method signature
    //     var obsoleteByteArray = await dataClient.GetDataBytes(Org, App, InstanceOwnerPartyId, _instanceId, _dataGuid);
    //     var obsoleteByteArrayContent = Encoding.UTF8.GetString(obsoleteByteArray);
    //     Assert.Equal(content, obsoleteByteArrayContent);
    //     // Test current byte[] method signature
    //     var byteArray = await dataClient.GetDataBytes(InstanceOwnerPartyId, _instanceId, _dataGuid);
    //     var byteArrayContent = Encoding.UTF8.GetString(byteArray);
    //     Assert.Equal(content, byteArrayContent);
    //     // Test obsolete method signature
    //     using (var stream = await dataClient.GetBinaryData(Org, App, InstanceOwnerPartyId, _instanceId, _dataGuid))
    //     {
    //         var bytes = new byte[stream.Length];
    //         await stream.ReadExactlyAsync(bytes, 0, bytes.Length);
    //         var resultContent = Encoding.UTF8.GetString(bytes);
    //         Assert.Equal(content, resultContent);
    //     }
    //     // Test current method signature
    //     using (var stream = await dataClient.GetBinaryData(InstanceOwnerPartyId, _instanceId, _dataGuid))
    //     {
    //         var bytes = new byte[stream.Length];
    //         await stream.ReadExactlyAsync(bytes, 0, bytes.Length);
    //         var resultContent = Encoding.UTF8.GetString(bytes);
    //         Assert.Equal(content, resultContent);
    //         await VerifyMocks(resultContent, "binary");
    //     }
    // }

    // [Fact]
    // public async Task TestGetBinaryData_TeaPotResult()
    // {
    //     var content = "binary-content";
    //     _fakeResponses.Add(
    //         new(
    //             HttpMethod.Get,
    //             $"{ApiStorageEndpoint}instances/{InstanceOwnerPartyId}/{_instanceId}/data/{_dataGuid}",
    //             null,
    //             HttpStatusCode.Unused,
    //             "application/octet-stream",
    //             content
    //         )
    //     );
    //     await using var serviceProvider = _services.BuildServiceProvider();
    //     var dataClient = serviceProvider.GetRequiredService<IDataClient>();

    //     // Test obsolete method signature
    //     var exception = await Assert.ThrowsAsync<PlatformHttpException>(() =>
    //         dataClient.GetBinaryData(Org, App, InstanceOwnerPartyId, _instanceId, _dataGuid)
    //     );
    //     Assert.Equal(HttpStatusCode.Unused, exception.Response.StatusCode);

    //     // Test current method signature
    //     exception = await Assert.ThrowsAsync<PlatformHttpException>(() =>
    //         dataClient.GetBinaryData(InstanceOwnerPartyId, _instanceId, _dataGuid)
    //     );
    //     Assert.Equal(HttpStatusCode.Unused, exception.Response.StatusCode);

    //     // Test Obsolete byte[] method signature
    //     exception = await Assert.ThrowsAsync<PlatformHttpException>(() =>
    //         dataClient.GetDataBytes(Org, App, InstanceOwnerPartyId, _instanceId, _dataGuid)
    //     );
    //     Assert.Equal(HttpStatusCode.Unused, exception.Response.StatusCode);

    //     // Test current byte[] method signature
    //     exception = await Assert.ThrowsAsync<PlatformHttpException>(() =>
    //         dataClient.GetDataBytes(InstanceOwnerPartyId, _instanceId, _dataGuid)
    //     );
    //     Assert.Equal(HttpStatusCode.Unused, exception.Response.StatusCode);

    //     await VerifyMocks(content, "binary-teapot");
    // }

    // [Fact]
    // public async Task UpdateBinaryData()
    // {
    //     var instanceIdentifier = new InstanceIdentifier(InstanceOwnerPartyId, _instanceId);

    //     var dataElement = new DataElement
    //     {
    //         Id = _dataGuid.ToString(),
    //         InstanceGuid = _instanceId.ToString(),
    //         ContentType = "application/pdf",
    //         DataType = "binaryDataType",
    //     };
    //     _fakeResponses.Add(
    //         new(
    //             HttpMethod.Put,
    //             $"{ApiStorageEndpoint}instances/{InstanceOwnerPartyId}/{_instanceId}/data/{_dataGuid}",
    //             "application/pdf",
    //             HttpStatusCode.OK,
    //             "application/json",
    //             JsonSerializer.Serialize(dataElement)
    //         )
    //     );

    //     await using var serviceProvider = _services.BuildServiceProvider();
    //     var dataClient = serviceProvider.GetRequiredService<IDataClient>();
    //     var result = await dataClient.UpdateBinaryData(
    //         instanceIdentifier,
    //         "application/pdf",
    //         "filename",
    //         _dataGuid,
    //         new MemoryStream(Encoding.UTF8.GetBytes("binary-content"))
    //     );

    //     await VerifyMocks(result, "binary-teapot");
    // }

    public class TestData
    {
        public string? Name { get; set; }
        public int? Age { get; set; }
    };

    public class TestDataJson : TestData { }

    [XmlRoot("TestData")]
    public class TestDataXml : TestData { }

    public class TestDataJsonXml : TestData { }

    [XmlRoot("TestData")]
    public class TestDataXmlJson : TestData { }

    private static TestData GetDataForType(string dataType)
    {
        return dataType switch
        {
            "jsonDataType" => new TestDataJson { Name = "ivar", Age = 36 },
            "xmlDataType" => new TestDataXml { Name = "ivar", Age = 36 },
            "xmlDefaultDataType" => new TestDataXmlJson { Name = "ivar", Age = 36 },
            "jsonDefaultDataType" => new TestDataJsonXml { Name = "ivar", Age = 36 },
            _ => throw new NotSupportedException($"Data type {dataType} not supported"),
        };
    }
}
