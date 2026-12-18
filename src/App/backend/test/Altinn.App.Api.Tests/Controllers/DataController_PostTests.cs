using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Altinn.App.Api.Models;
using Altinn.App.Api.Tests.Data;
using Altinn.App.Api.Tests.Data.apps.tdd.contributer_restriction.models;
using Altinn.App.Core.Features;
using Altinn.App.Core.Infrastructure.Clients.Storage;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.App.Tests.Common.Mocks;
using Altinn.Platform.Storage.Interface.Models;
using App.IntegrationTests.Mocks.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

public class DataController_PostTests : ApiTestBase
{
    private static readonly string _org = "tdd";
    private static readonly string _app = "contributer-restriction";
    private static readonly int _instanceOwnerPartyId = 500600;
    private static readonly Guid _instanceGuid = Guid.Parse("09e16a2d-e009-4f3a-940b-da1ea54a18b4");
    private readonly string _formElementId = "c52f40dd-11d1-4e24-b13b-4fcfdf6ca1c6";

    private readonly Mock<IDataProcessor> _dataProcessor = new(MockBehavior.Strict);
    private readonly Mock<IDataWriteProcessor> _dataWriteProcessor = new(MockBehavior.Strict);

    public DataController_PostTests(ITestOutputHelper outputHelper)
        : base(outputHelper)
    {
        TestData.PrepareInstance(_org, _app, _instanceOwnerPartyId, _instanceGuid);
        OverrideServicesForAllTests = (services) =>
        {
            services.AddSingleton(_dataProcessor.Object);
            services.AddSingleton(_dataWriteProcessor.Object);
        };
    }

    [Fact]
    public async Task PostFormElement_DataProcessorsModifiesOtherElement_ReturnsChanges()
    {
        string dataTypeString = "default";
        var storage = CreateStorageInterceptorFromTestData(_org, _app, _instanceOwnerPartyId, _instanceGuid);
        using var storageInvoker = new HttpMessageInvoker(storage);
        SendAsync = message => storageInvoker.SendAsync(message, CancellationToken.None);

        // Increase max count to allow for adding a new element
        OverrideServicesForThisTest = (services) =>
        {
            UseHttpDataClient(services);
            services.AddSingleton(
                AppFilesMutationHook.ApplicationMetadata(appMetadata =>
                {
                    var dataType = Assert.Single(appMetadata.DataTypes, d => d.Id == dataTypeString);
                    dataType.MaxCount = 2;
                })
            );
        };

        // DataWriteProcessor is not called on POST (for historical reasons)
        ProcessDataWrite((instance, data, previousData, language) => Task.CompletedTask, Times.Never());

        // Update the added form data in IDataProcessor
        RegisterProcessDataRead((instance, dataId, data, language) => Task.CompletedTask, Times.Never());

        // Update the original form data in IDataWriteProcessor
        RegisterProcessWriterDataWrite(
            "Task_1",
            async (instanceDataMutator, changes, language) =>
            {
                var (_, originalDataElement) = Assert.Single(
                    instanceDataMutator.GetDataElements(),
                    d => d.dataElement.Id == _formElementId
                );
                var postedSkjema = Assert.IsType<Skjema>(Assert.Single(changes.FormDataChanges).CurrentFormData);
                Assert.Equal("fromClient", postedSkjema.Melding!.Random);
                postedSkjema.Melding.Name = "FromDataProcessor";
                var originalData = await instanceDataMutator.GetFormData(originalDataElement);
                var skjema = Assert.IsType<Skjema>(originalData);
                // default.calculation.json has run on the original element too, with no name to concatenate
                Assert.Null(skjema.Melding!.Name);
                Assert.Equal("Hello ", skjema.Melding.CalculatedFixedValue);
                skjema.Melding = new() { Name = "FromDataWriteProcessor" };
            },
            Times.Once()
        );

        HttpClient client = GetRootedUserClient(_org, _app, 1337, _instanceOwnerPartyId, authenticationLevel: 2);
        var content = JsonContent.Create(new Skjema() { Melding = new() { Random = "fromClient" } });
        var response = await client.PostAsync(
            $"/{_org}/{_app}/instances/{_instanceOwnerPartyId}/{_instanceGuid}/data/{dataTypeString}",
            content
        );

        var parsedResponse = await VerifyStatusAndDeserialize<DataPostResponse>(response, HttpStatusCode.OK);
        Assert.Equal(2, parsedResponse.NewDataModels.Count);

        var existingResponse = Assert.Single(
            parsedResponse.NewDataModels,
            r => r.DataElementId.ToString() == _formElementId
        );
        var newResponse = Assert.Single(
            parsedResponse.NewDataModels,
            r => r.DataElementId.ToString() != _formElementId
        );

        var existingData = Assert.IsType<JsonElement>(existingResponse.Data).Deserialize<Skjema>()!;
        Assert.Equal("FromDataWriteProcessor", existingData.Melding!.Name);
        var newData = Assert.IsType<JsonElement>(newResponse.Data).Deserialize<Skjema>()!;
        Assert.Equal("FromDataProcessor", newData.Melding?.Name);
        Assert.Equal("fromClient", newData.Melding!.Random);

        // Verify stored data
        var (_, storedData) = storage.GetInstanceAndData(_instanceOwnerPartyId, _instanceGuid);
        var newDataStored = Encoding.UTF8.GetString(storedData[parsedResponse.NewDataElementId.ToString()]);
        Assert.Contains("fromClient", newDataStored);
        Assert.Contains("FromDataProcessor", newDataStored);

        var oldDataStored = Encoding.UTF8.GetString(storedData[_formElementId]);
        Assert.Contains("FromDataWriteProcessor", oldDataStored);

        _dataProcessor.Verify();
        _dataWriteProcessor.Verify();
    }

    [Fact]
    public async Task PostBinaryElement_DataProcessorAbandons_ReturnsIssues()
    {
        // Setup test data
        var binaryData = new byte[] { 1, 2, 3, 4, 5 };
        var binaryDataType = "specificFileType";

        ProcessDataWrite((instance, data, previousData, language) => Task.CompletedTask, Times.Never());
        RegisterProcessDataRead((instance, dataId, data, language) => Task.CompletedTask, Times.Never());
        RegisterProcessWriterDataWrite(
            "Task_1",
            (instanceDataMutator, changes, language) =>
            {
                Assert.Null(language); // No language is set
                var data = Assert.Single(changes.BinaryDataChanges);
                Assert.Equivalent(binaryData, data.CurrentBinaryData.ToArray(), strict: true);
                instanceDataMutator.AbandonAllChanges([
                    new()
                    {
                        DataElementId = data.DataElement?.Id,
                        Severity = ValidationIssueSeverity.Error,
                        Code = "ABANDONED",
                        Description = "BinaryData is incorrect",
                    },
                ]);
                return Task.CompletedTask;
            },
            Times.Exactly(1)
        );

        HttpClient client = GetRootedUserClient(_org, _app, 1337, _instanceOwnerPartyId, authenticationLevel: 2);

        // Update data element
        var updateDataElementContent = new ByteArrayContent(binaryData)
        {
            Headers =
            {
                ContentType = new MediaTypeHeaderValue("application/pdf"),
                ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = "test.pdf" },
            },
        };

        var response = await client.PostAsync(
            $"/{_org}/{_app}/instances/{_instanceOwnerPartyId}/{_instanceGuid}/data/{binaryDataType}",
            updateDataElementContent
        );

        var responseParsed = await VerifyStatusAndDeserialize<ProblemDetails>(response, HttpStatusCode.BadRequest);

        Assert.NotNull(responseParsed);

        var issue = Assert.Single(
            Assert
                .IsType<JsonElement>(Assert.Contains("uploadValidationIssues", responseParsed.Extensions))
                .Deserialize<List<ValidationIssueWithSource>>()!
        );
        Assert.Equal("ABANDONED", issue.Code);
        Assert.Equal("BinaryData is incorrect", issue.Description);

        // Verify stored data
        var readInstanceResponse = await client.GetAsync(
            $"/{_org}/{_app}/instances/{_instanceOwnerPartyId}/{_instanceGuid}"
        );
        var endInstance = await VerifyStatusAndDeserialize<Instance>(readInstanceResponse, HttpStatusCode.OK);
        Assert.Single(endInstance.Data);

        _dataProcessor.Verify();
        _dataWriteProcessor.Verify();
    }

    [Fact]
    public async Task PostBinaryElement_DataWriteProcessorAddsAndRemovesElements()
    {
        // Setup test data
        var binaryData = new byte[] { 1, 2, 3, 4, 5 };
        var binaryDataType = "specificFileType";
        var storage = CreateStorageInterceptorFromTestData(_org, _app, _instanceOwnerPartyId, _instanceGuid);
        using var storageInvoker = new HttpMessageInvoker(storage);
        SendAsync = message => storageInvoker.SendAsync(message, CancellationToken.None);
        OverrideServicesForThisTest = UseHttpDataClient;

        ProcessDataWrite((instance, data, previousData, language) => Task.CompletedTask, Times.Never());
        RegisterProcessDataRead((instance, dataId, data, language) => Task.CompletedTask, Times.Never());
        RegisterProcessWriterDataWrite(
            "Task_1",
            async (instanceDataMutator, changes, language) =>
            {
                var data = Assert.Single(changes.BinaryDataChanges);
                Assert.Equivalent(binaryData, data.CurrentBinaryData.ToArray(), strict: true);
                instanceDataMutator.AddBinaryDataElement("specificFileType", "application/pdf", "test.pdf", binaryData);
                var toDelete = Assert.Single(instanceDataMutator.Instance.Data);
                Assert.Equal("default", toDelete.DataType);
                instanceDataMutator.RemoveDataElement(toDelete);
                await Task.CompletedTask;
            },
            Times.Exactly(1)
        );

        HttpClient client = GetRootedUserClient(_org, _app, 1337, _instanceOwnerPartyId, authenticationLevel: 2);

        // Update data element
        var updateDataElementContent = new ByteArrayContent(binaryData)
        {
            Headers =
            {
                ContentType = new MediaTypeHeaderValue("application/pdf"),
                ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = "test.pdf" },
            },
        };

        var response = await client.PostAsync(
            $"/{_org}/{_app}/instances/{_instanceOwnerPartyId}/{_instanceGuid}/data/{binaryDataType}",
            updateDataElementContent
        );
        var responseAsString = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(responseAsString);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var responseParsed = await VerifyStatusAndDeserialize<DataPostResponse>(response, HttpStatusCode.OK);

        Assert.NotNull(responseParsed);

        Assert.Equal(2, responseParsed.Instance.Data.Count);
        Assert.All(responseParsed.Instance.Data, d => Assert.Equal("specificFileType", d.DataType));

        var dataGuid = responseParsed.NewDataElementId;
        Assert.NotEqual(Guid.Empty, dataGuid);

        // Verify stored data
        var (_, storedData) = storage.GetInstanceAndData(_instanceOwnerPartyId, _instanceGuid);
        var returnedBinary = storedData[dataGuid.ToString()];
        Assert.Equivalent(binaryData, returnedBinary, strict: true);

        _dataProcessor.Verify();
        _dataWriteProcessor.Verify();
    }

    private delegate Task ProcessDataWriterWriteDelegate(
        IInstanceDataMutator instanceDataMutator,
        DataElementChanges changes,
        string? language
    );

    private void RegisterProcessWriterDataWrite(string taskId, ProcessDataWriterWriteDelegate write, Times times)
    {
        _dataWriteProcessor
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<IInstanceDataMutator>(),
                    taskId,
                    It.IsAny<DataElementChanges>(),
                    It.IsAny<string?>()
                )
            )
            .Returns(
                (IInstanceDataMutator instanceDataMutator, string _, DataElementChanges changes, string? language) =>
                    write(instanceDataMutator, changes, language)
            )
            .Verifiable(times);
    }

    private delegate Task ProcessDataReadDelegate(Instance instance, Guid dataId, object data, string? language);

    private void RegisterProcessDataRead(ProcessDataReadDelegate read, Times times)
    {
        _dataProcessor
            .Setup(p =>
                p.ProcessDataRead(It.IsAny<Instance>(), It.IsAny<Guid>(), It.IsAny<object>(), It.IsAny<string?>())
            )
            .Returns(
                (Instance instance, Guid dataId, object data, string? language) =>
                    read(instance, dataId, data, language)
            )
            .Verifiable(times);
    }

    private delegate Task ProcessDataWriteDelegate(
        Instance instance,
        object data,
        object previousData,
        string? language
    );

    private void ProcessDataWrite(ProcessDataWriteDelegate write, Times times)
    {
        _dataProcessor
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid>(),
                    It.IsAny<object>(),
                    It.IsAny<object>(),
                    It.IsAny<string?>()
                )
            )
            .Returns(
                (Instance instance, Guid dataGuid, object data, object previousData, string? language) =>
                    write(instance, data, previousData, language)
            )
            .Verifiable(times);
    }

    private static StorageClientInterceptor CreateStorageInterceptorFromTestData(
        string org,
        string app,
        int instanceOwnerPartyId,
        Guid instanceGuid
    )
    {
        var metadataJson = File.ReadAllText(TestData.GetApplicationMetadataPath(org, app));
        var applicationMetadata = JsonSerializer.Deserialize<ApplicationMetadata>(metadataJson, JsonSerializerOptions)!;
        var storage = new StorageClientInterceptor(applicationMetadata);
        var instance = TestData.GetInstance(org, app, instanceOwnerPartyId, instanceGuid).GetAwaiter().GetResult();
        instance.Data = Directory
            .GetFiles(TestData.GetDataDirectory(org, app, instanceOwnerPartyId, instanceGuid), "*.json")
            .Where(file => !file.Contains(".pretest", StringComparison.Ordinal))
            .Select(file => JsonSerializer.Deserialize<DataElement>(File.ReadAllText(file), JsonSerializerOptions)!)
            .ToList();
        storage.AddInstance(instance);

        foreach (var dataElement in instance.Data)
        {
            var dataElementGuid = Guid.Parse(dataElement.Id);
            var blobPath = TestData.GetDataBlobPath(org, app, instanceOwnerPartyId, instanceGuid, dataElementGuid);
            if (File.Exists(blobPath))
            {
                storage.AddDataRaw(dataElementGuid, File.ReadAllBytes(blobPath));
            }
        }

        return storage;
    }

    private static void UseHttpDataClient(IServiceCollection services)
    {
        services.RemoveAll<IDataClient>();
        services.AddHttpClient<IDataClient, DataClient>();
    }
}
