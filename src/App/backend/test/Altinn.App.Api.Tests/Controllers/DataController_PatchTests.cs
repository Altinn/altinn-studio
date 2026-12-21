using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Altinn.App.Api.Controllers;
using Altinn.App.Api.Models;
using Altinn.App.Api.Tests.Data;
using Altinn.App.Api.Tests.Data.apps.tdd.contributer_restriction.models;
using Altinn.App.Api.Tests.Mocks;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Language;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using App.IntegrationTests.Mocks.Services;
using Json.More;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

public class DataControllerPatchTests : ApiTestBase
{
    internal static readonly JsonSerializerOptions _jsonSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        UnknownTypeHandling = JsonUnknownTypeHandling.JsonElement,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // Define constants
    private const string Org = "tdd";
    private const string App = "contributer-restriction";
    private const int UserId = 1337;
    private const int InstanceOwnerPartyId = 500600;
    private static readonly Guid _instanceGuid = new("0fc98a23-fe31-4ef5-8fb9-dd3f479354ce");
    private static readonly string _instanceId = $"{InstanceOwnerPartyId}/{_instanceGuid}";
    private static readonly Guid _dataGuid = new("fc121812-0336-45fb-a75c-490df3ad5109");
    private static readonly Guid _binaryDataGuid = new("fc121812-0336-45fb-a75c-490df3ad510a");

    // Define mocks
    private readonly Mock<IDataProcessor> _dataProcessorMock = new(MockBehavior.Strict);
    private readonly Mock<IFormDataValidator> _formDataValidatorMock = new(MockBehavior.Strict);

    private HttpClient? _client;

    private HttpClient GetClient() => _client ??= GetRootedUserClient(Org, App, UserId, InstanceOwnerPartyId);

    // Constructor with common setup
    public DataControllerPatchTests(ITestOutputHelper outputHelper)
        : base(outputHelper)
    {
        _formDataValidatorMock.SetupGet(v => v.NoIncrementalValidation).Returns(false);
        _formDataValidatorMock.SetupGet(v => v.ShouldRunAfterRemovingHiddenData).Returns(false);
        _formDataValidatorMock.Setup(v => v.DataType).Returns("9edd53de-f46f-40a1-bb4d-3efb93dc113d");
        _formDataValidatorMock.Setup(v => v.ValidationSource).Returns("Not a valid validation source");
        OverrideServicesForAllTests = (services) =>
        {
            services.AddSingleton(_dataProcessorMock.Object);
            services.AddSingleton(_formDataValidatorMock.Object);
        };
        TestData.PrepareInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
    }

    // Helper method to call the API
    private async Task<(
        HttpResponseMessage response,
        string responseString,
        TResponse parsedResponse
    )> CallPatchApi<TResponse>(
        List<JsonPatchOperation> patch,
        List<string>? ignoredValidators,
        HttpStatusCode expectedStatus,
        string? language = null
    )
    {
        var url = $"/{Org}/{App}/instances/{_instanceId}/data/{_dataGuid}";
        if (language is not null)
        {
            url += $"?language={language}";
        }
        OutputHelper.WriteLine($"Calling PATCH {url}");
        var serializedPatch = JsonSerializer.Serialize(
            new DataPatchRequest() { Patch = patch, IgnoredValidators = ignoredValidators },
            _jsonSerializerOptions
        );
        OutputHelper.WriteLine(serializedPatch);
        using var updateDataElementContent = new StringContent(serializedPatch, Encoding.UTF8, "application/json");
        var response = await GetClient().PatchAsync(url, updateDataElementContent);
        var responseString = await response.Content.ReadAsStringAsync();
        using var responseParsedRaw = JsonDocument.Parse(responseString);
        OutputHelper.WriteLine("\nResponse:");
        OutputHelper.WriteLine(JsonSerializer.Serialize(responseParsedRaw, _jsonSerializerOptions));
        Assert.Equal(expectedStatus, response.StatusCode);
        var responseObject = JsonSerializer.Deserialize<TResponse>(responseString, _jsonSerializerOptions)!;
        return (response, responseString, responseObject);
    }

    // Helper method to call the API
    private async Task<(
        HttpResponseMessage response,
        string responseString,
        TResponse parsedResponse
    )> CallPatchMultipleApi<TResponse>(
        DataPatchRequestMultiple requestMultiple,
        HttpStatusCode expectedStatus,
        string? language = null
    )
    {
        var url = $"/{Org}/{App}/instances/{_instanceId}/data";
        if (language is not null)
        {
            url += $"?language={language}";
        }
        OutputHelper.WriteLine($"Calling PATCH {url}");
        var serializedPatch = JsonSerializer.Serialize(requestMultiple, _jsonSerializerOptions);
        OutputHelper.WriteLine(serializedPatch);
        using var updateDataElementContent = new StringContent(serializedPatch, Encoding.UTF8, "application/json");
        var response = await GetClient().PatchAsync(url, updateDataElementContent);
        var responseString = await response.Content.ReadAsStringAsync();
        using var responseParsedRaw = JsonDocument.Parse(responseString);
        OutputHelper.WriteLine("\nResponse:");
        OutputHelper.WriteLine(JsonSerializer.Serialize(responseParsedRaw, _jsonSerializerOptions));
        Assert.Equal(expectedStatus, response.StatusCode);
        var responseObject = JsonSerializer.Deserialize<TResponse>(responseString, _jsonSerializerOptions)!;
        return (response, responseString, responseObject);
    }

    [Fact]
    public async Task Patch_WhenContentChangedAfterInstanceRead_ReturnsConflictWithReloadInstructions()
    {
        var storageMetadata = new ApiTestStorageMetadata();
        OverrideServicesForThisTest = services => services.Replace(ServiceDescriptor.Singleton(storageMetadata));
        _ = GetClient();
        storageMetadata.BumpDataElementBeforeNextContentRead(
            new InstanceIdentifier(InstanceOwnerPartyId, _instanceGuid),
            _dataGuid
        );
        var patch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/melding/name", "value": "Ola Olsen" }
            ]
            """
        );

        var (response, responseBody, problemDetails) = await CallPatchApi<ProblemDetails>(
            patch,
            ignoredValidators: null,
            HttpStatusCode.Conflict
        );

        Assert.Equal(StatusCodes.Status409Conflict, problemDetails.Status);
        Assert.Equal("Data element content conflict", problemDetails.Title);
        Assert.Contains("Reload the instance data and retry the request.", problemDetails.Detail);
        Assert.Contains(_dataGuid.ToString(), problemDetails.Detail);

        var expectedConflict = new ConflictObjectResult(
            InstanceStateConflictResult.Create(
                new DataElementContentConflictException(
                    $"{InstanceOwnerPartyId}/{_instanceGuid}",
                    _dataGuid,
                    new InvalidOperationException("stale")
                )
            )
        );
        var expectedHttpContext = new DefaultHttpContext { RequestServices = Services };
        await using var expectedBody = new MemoryStream();
        expectedHttpContext.Response.Body = expectedBody;
        await expectedConflict.ExecuteResultAsync(
            new ActionContext(expectedHttpContext, new RouteData(), new ActionDescriptor())
        );
        expectedBody.Position = 0;
        using var expectedBodyReader = new StreamReader(expectedBody);
        string expectedResponseBody = await expectedBodyReader.ReadToEndAsync();

        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(
            "application/problem+json",
            MediaTypeHeaderValue.Parse(expectedHttpContext.Response.ContentType!).MediaType
        );
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(responseBody), JsonNode.Parse(expectedResponseBody)));
    }

    [Fact]
    public async Task PatchMultiple_WhenExpectedProcessStateVersionIsExplicitZero_ReturnsPreconditionFailedBeforeMutation()
    {
        var storageMetadata = new ApiTestStorageMetadata();
        OverrideServicesForThisTest = services => services.Replace(ServiceDescriptor.Singleton(storageMetadata));
        var patch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/melding/name", "value": "Ola Olsen" }
            ]
            """
        );
        var request = new DataPatchRequestMultiple
        {
            ExpectedProcessStateVersion = 0,
            Patches = [new(_dataGuid, patch)],
        };
        string serializedRequest = JsonSerializer.Serialize(request, _jsonSerializerOptions);
        using JsonDocument serializedDocument = JsonDocument.Parse(serializedRequest);
        Assert.Equal(0, serializedDocument.RootElement.GetProperty("expectedProcessStateVersion").GetInt32());

        var (response, _, problemDetails) = await CallPatchMultipleApi<ProblemDetails>(
            request,
            HttpStatusCode.PreconditionFailed
        );

        Assert.Equal(StatusCodes.Status412PreconditionFailed, problemDetails.Status);
        Assert.Equal("Process state has changed", problemDetails.Title);
        Assert.Equal(0, ((JsonElement)problemDetails.Extensions["expectedVersion"]!).GetInt32());
        Assert.True(((JsonElement)problemDetails.Extensions["actualVersion"]!).GetInt32() > 0);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(0, storageMetadata.AggregateMutationRequestCount);
        _dataProcessorMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ConcurrentPatches_WhenFirstUnitOfWorkSaves_SecondReturnsConflictWithReloadInstructions()
    {
        var storageMetadata = new ApiTestStorageMetadata();
        var coordinator = new ConcurrentPatchDataWriteProcessor(storageMetadata);
        OverrideServicesForThisTest = services =>
        {
            services.Replace(ServiceDescriptor.Singleton(storageMetadata));
            services.RemoveAll<IDataWriteProcessor>();
            services.AddSingleton<IDataWriteProcessor>(coordinator);
        };
        _dataProcessorMock
            .Setup(p =>
                p.ProcessDataWrite(It.IsAny<Instance>(), _dataGuid, It.IsAny<object>(), It.IsAny<object?>(), null)
            )
            .Returns(Task.CompletedTask);

        async Task<HttpResponseMessage> SendPatch(string name)
        {
            var patch = JsonPatchOperation.ParseList(
                $$"""
                [
                    { "op": "replace", "path": "/melding/name", "value": "{{name}}" }
                ]
                """
            );
            var request = new DataPatchRequest { Patch = patch };
            using JsonContent content = JsonContent.Create(request, options: _jsonSerializerOptions);
            return await GetClient().PatchAsync($"/{Org}/{App}/instances/{_instanceId}/data/{_dataGuid}", content);
        }

        Task<HttpResponseMessage> firstResponseTask = SendPatch("First save");
        await coordinator.FirstUnitOfWorkReady.WaitAsync(TimeSpan.FromSeconds(10));
        Task<HttpResponseMessage> secondResponseTask = SendPatch("Second save");

        using HttpResponseMessage firstResponse = await firstResponseTask;
        using HttpResponseMessage secondResponse = await secondResponseTask;

        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        var problemDetails = await VerifyStatusAndDeserialize<ProblemDetails>(secondResponse, HttpStatusCode.Conflict);
        Assert.Equal(StatusCodes.Status409Conflict, problemDetails.Status);
        Assert.Equal("Instance data conflict", problemDetails.Title);
        Assert.Contains("Reload the instance data and retry the request.", problemDetails.Detail);
        Assert.Equal("application/problem+json", secondResponse.Content.Headers.ContentType?.MediaType);
        _dataProcessorMock.Verify(
            p => p.ProcessDataWrite(It.IsAny<Instance>(), _dataGuid, It.IsAny<object>(), It.IsAny<object?>(), null),
            Times.Exactly(2)
        );
    }

    [Fact]
    public async Task ValidName_ReturnsOk()
    {
        _dataProcessorMock
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<object>(),
                    It.IsAny<object?>(),
                    null
                )
            )
            .Returns(
                (Instance instance, Guid? dataGuid, object skjema, object? existingData, string language) =>
                    Task.CompletedTask
            );

        // Update data element
        var patch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/melding/name", "value": "Ola Olsen" }
            ]
            """
        );

        var (_, _, parsedResponse) = await CallPatchApi<DataPatchResponse>(patch, null, HttpStatusCode.OK);

        Assert.Empty(Assert.Contains("Required", parsedResponse.ValidationIssues));

        var newModelElement = Assert.IsType<JsonElement>(parsedResponse.NewDataModel);
        var newModel = newModelElement.Deserialize<Skjema>()!;
        Assert.Equal("Ola Olsen", newModel.Melding!.Name);

        _dataProcessorMock.Verify(
            p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.Is<Guid>(dataId => dataId == _dataGuid),
                    It.IsAny<Skjema>(),
                    It.IsAny<Skjema?>(),
                    null
                ),
            Times.Exactly(1)
        );
        _dataProcessorMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ValidName_RunsCalculation()
    {
        _dataProcessorMock
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<object>(),
                    It.IsAny<object?>(),
                    null
                )
            )
            .Returns(Task.CompletedTask);

        // default.calculation.json sets melding.calculated-fixed-value from melding.name
        var patch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/melding/name", "value": "Ola" }
            ]
            """
        );

        var (_, _, parsedResponse) = await CallPatchApi<DataPatchResponse>(patch, null, HttpStatusCode.OK);

        var newModelElement = Assert.IsType<JsonElement>(parsedResponse.NewDataModel);
        var newModel = newModelElement.Deserialize<Skjema>()!;
        Assert.Equal("Ola", newModel.Melding!.Name);
        Assert.Equal("Hello Ola", newModel.Melding.CalculatedFixedValue);
    }

    [Fact]
    public async Task Patch_ReturnsInstanceWithAppSelfLinks()
    {
        _dataProcessorMock
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<object>(),
                    It.IsAny<object?>(),
                    null
                )
            )
            .Returns(Task.CompletedTask);

        // The frontend replaces its instance's data elements with the ones in the response on every save,
        // so the app self links must be set, also on the obsolete single-element endpoint
        var patch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/melding/name", "value": "Ola Olsen" }
            ]
            """
        );
        var (_, _, parsedResponse) = await CallPatchApi<DataPatchResponse>(patch, null, HttpStatusCode.OK);
        AssertAppSelfLinks(parsedResponse.Instance);

        var patchMultiple = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/melding/name", "value": "Kari Olsen" }
            ]
            """
        );
        var (_, _, parsedMultipleResponse) = await CallPatchMultipleApi<DataPatchResponseMultiple>(
            new DataPatchRequestMultiple() { Patches = [new(_dataGuid, patchMultiple)], IgnoredValidators = [] },
            HttpStatusCode.OK
        );
        AssertAppSelfLinks(parsedMultipleResponse.Instance);
    }

    private static void AssertAppSelfLinks(Instance instance)
    {
        string instanceSelfLink = $"https://localhost/{Org}/{App}/instances/{instance.Id}";
        Assert.Equal(instanceSelfLink, instance.SelfLinks?.Apps);
        Assert.NotEmpty(instance.Data);
        Assert.All(
            instance.Data,
            dataElement => Assert.Equal($"{instanceSelfLink}/data/{dataElement.Id}", dataElement.SelfLinks?.Apps)
        );
    }

    [Fact]
    public async Task MultiplePatches_AppliesCorrectly()
    {
        const string prefillDataType = "prefill-data-type";
        var storageMetadata = new ApiTestStorageMetadata();
        OverrideServicesForThisTest = (services) =>
        {
            services.Replace(ServiceDescriptor.Singleton(storageMetadata));
            services.AddSingleton(
                AppFilesMutationHook.ApplicationMetadata(
                    (app) =>
                    {
                        app.DataTypes.Add(
                            new DataType()
                            {
                                Id = prefillDataType,
                                AllowedContentTypes = new List<string> { "application/json" },
                                AppLogic = new()
                                {
                                    ClassRef =
                                        "Altinn.App.Api.Tests.Data.apps.tdd.contributer_restriction.models.Skjema",
                                },
                            }
                        );
                    }
                )
            );
        };
        _dataProcessorMock
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<object>(),
                    It.IsAny<object?>(),
                    null
                )
            )
            .Returns(Task.CompletedTask)
            .Verifiable(Times.Exactly(2));

        // Initialize extra data element
        using var content = new StringContent("""{"melding":{}}""", Encoding.UTF8, "application/json");
        var createExtraElementResponse = await GetClient()
            .PostAsync($"{Org}/{App}/instances/{_instanceId}/data?dataType={prefillDataType}", content);
        var createExtraElementResponseString = await createExtraElementResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(createExtraElementResponseString);
        Assert.Equal(HttpStatusCode.Created, createExtraElementResponse.StatusCode);
        var extraDataId = JsonSerializer
            .Deserialize<DataElement>(createExtraElementResponseString, _jsonSerializerOptions)
            ?.Id;
        Assert.NotNull(extraDataId);
        var extraDataGuid = Guid.Parse(extraDataId!);

        // Update data element
        var patch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/melding/name", "value": "Ola Olsen" }
            ]
            """
        );
        var patch2 = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/melding/name", "value": "Kari Olsen" }
            ]
            """
        );
        var request = new DataPatchRequestMultiple()
        {
            Patches = new() { new(_dataGuid, patch), new(extraDataGuid, patch2) },
            IgnoredValidators = [],
        };
        int mutationRequestCountBeforePatch = storageMetadata.AggregateMutationRequestCount;

        var (_, _, parsedResponse) = await CallPatchMultipleApi<DataPatchResponseMultiple>(request, HttpStatusCode.OK);

        Assert.Empty(Assert.Single(parsedResponse.ValidationIssues, p => p.Source == "Required").Issues);
        Assert.Single(parsedResponse.Instance.Data, d => d.DataType == prefillDataType);

        Assert.Equal(2, parsedResponse.NewDataModels.Count);
        var newData = Assert
            .IsType<JsonElement>(Assert.Single(parsedResponse.NewDataModels, d => d.DataElementId == _dataGuid).Data)
            .Deserialize<Skjema>()!;
        Assert.Equal("Ola Olsen", newData.Melding!.Name);

        var newExtraData = Assert
            .IsType<JsonElement>(
                Assert.Single(parsedResponse.NewDataModels, d => d.DataElementId == extraDataGuid).Data
            )
            .Deserialize<Skjema>()!;
        Assert.Equal("Kari Olsen", newExtraData.Melding!.Name);

        Assert.Equal(mutationRequestCountBeforePatch + 1, storageMetadata.AggregateMutationRequestCount);
        _dataProcessorMock.Verify();
    }

    [Fact]
    public async Task NullName_ReturnsOkAndValidationError()
    {
        _dataProcessorMock
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<object>(),
                    It.IsAny<object?>(),
                    null
                )
            )
            .Returns(
                (Instance instance, Guid? dataGuid, object skjema, object? existingData, string language) =>
                    Task.CompletedTask
            );
        // Update data element
        var patch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "test", "path": "/melding/name", "value": null },
                { "op": "replace", "path": "/melding/name", "value": null }
            ]
            """
        );

        var (_, _, parsedResponse) = await CallPatchApi<DataPatchResponse>(patch, null, HttpStatusCode.OK);

        var newModelElement = Assert.IsType<JsonElement>(parsedResponse.NewDataModel);
        var newModel = newModelElement.Deserialize<Skjema>()!;
        Assert.Null(newModel.Melding!.Name);

        var requiredList = Assert.Contains("Required", parsedResponse.ValidationIssues);
        var requiredName = Assert.Single(requiredList);
        Assert.Equal("melding.name", requiredName.Field);
        Assert.Equal(
            "melding.name is required in component with id Task_1.page.name for binding simpleBinding",
            requiredName.Description
        );

        // Run full validation to see that result is the same
        using var client = GetRootedUserClient(Org, App, UserId, InstanceOwnerPartyId);
        var validationResponse = await client.GetAsync($"/{Org}/{App}/instances/{_instanceId}/validate");
        Assert.Equal(HttpStatusCode.OK, validationResponse.StatusCode);
        var validationResponseString = await validationResponse.Content.ReadAsStringAsync();
        var validationResponseObject = JsonSerializer.Deserialize<List<ValidationIssueWithSource>>(
            validationResponseString,
            _jsonSerializerOptions
        )!;
        Assert.Equivalent(
            parsedResponse.ValidationIssues.Values.SelectMany(d => d),
            validationResponseObject,
            strict: true
        );

        _dataProcessorMock.Verify(
            p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.Is<Guid>(dataId => dataId == _dataGuid),
                    It.IsAny<Skjema>(),
                    It.IsAny<Skjema?>(),
                    null
                ),
            Times.Exactly(1)
        );
        _dataProcessorMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task InvalidTestValue_ReturnsConflict()
    {
        OverrideServicesForThisTest = (services) =>
        {
            services.AddTelemetrySink(
                additionalActivitySources: source => source.Name == "Microsoft.AspNetCore",
                additionalMeters: source => source.Name == "Microsoft.AspNetCore.Hosting",
                filterMetrics: metric => metric.Name == "http.server.request.duration"
            );
        };

        // Update data element
        var patch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "test", "path": "/melding/name", "value": "Not correct previous value" },
                { "op": "replace", "path": "/melding/name", "value": null }
            ]
            """
        );

        var (_, _, parsedResponse) = await CallPatchApi<ProblemDetails>(patch, null, HttpStatusCode.Conflict);

        Assert.Equal(
            "Test operation 0 failed: the value at `/melding/name` is not equal to the expected value.",
            parsedResponse.Detail
        );

        _dataProcessorMock.VerifyNoOtherCalls();

        await Verify(await GetTelemetrySnapshot(numberOfActivities: 1, numberOfMetrics: 1));
    }

    [Fact]
    public async Task InvalidTestPath_ReturnsPreconditionFailed()
    {
        // Update data element
        var patch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "test", "path": "/melding/name-error", "value": null },
                { "op": "replace", "path": "/melding/name", "value": null }
            ]
            """
        );

        var (_, _, parsedResponse) = await CallPatchApi<ProblemDetails>(
            patch,
            null,
            HttpStatusCode.UnprocessableContent
        );

        Assert.Equal(
            "Operation 0 (test `/melding/name-error`) failed: Path `/melding/name-error` could not be reached.",
            parsedResponse.Detail
        );

        _dataProcessorMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task InvalidJsonPointer_ReturnsUnprocessableContent()
    {
        // Update data element
        var pointer = "/not/a pointer";
        var patch = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "test", "path": "{{pointer}}", "value": null },
                { "op": "replace", "path": "{{pointer}}", "value": "Ivar" }
            ]
            """
        );

        var (_, _, parsedResponse) = await CallPatchApi<ProblemDetails>(
            patch,
            null,
            HttpStatusCode.UnprocessableContent
        );

        Assert.Equal(
            "Operation 0 (test `/not/a pointer`) failed: Path `/not/a pointer` could not be reached.",
            parsedResponse.Detail
        );

        _dataProcessorMock.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("a")]
    [InlineData("/a~2")]
    public async Task MalformedJsonPointer_ReturnsBadRequest(string path)
    {
        // ParseList rejects these pointers, so send the request body as text to reach the endpoint
        var url = $"/{Org}/{App}/instances/{_instanceId}/data/{_dataGuid}";
        using var content = new StringContent(
            $$$"""{"patch":[{"op":"replace","path":"{{{path}}}","value":1}]}""",
            Encoding.UTF8,
            "application/json"
        );

        var response = await GetClient().PatchAsync(url, content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var responseString = await response.Content.ReadAsStringAsync();
        Assert.Contains("is not a valid JSON Pointer", responseString);
        _dataProcessorMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TestEmptyListAndInsertElement_ReturnsNewModel()
    {
        _dataProcessorMock
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<object>(),
                    It.IsAny<object?>(),
                    null
                )
            )
            .Returns(
                (Instance instance, Guid? dataGuid, object skjema, object? existingData, string language) =>
                    Task.CompletedTask
            );

        // Update data element
        var pointer = "/melding/nested_list";
        var patch = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "test", "path": "{{pointer}}", "value": [] },
                { "op": "add", "path": "{{pointer}}", "value": [{"key": "newKey"}] }
            ]
            """
        );

        var (_, _, parsedResponse) = await CallPatchApi<DataPatchResponse>(patch, null, HttpStatusCode.OK);

        var newModel = Assert.IsType<JsonElement>(parsedResponse.NewDataModel).Deserialize<Skjema>()!;
        var listItem = Assert.Single(newModel.Melding!.NestedList!);
        Assert.Equal("newKey", listItem.Key);

        Assert.Contains(Assert.Contains("Required", parsedResponse.ValidationIssues), i => i.Field == "melding.name");

        _dataProcessorMock.Verify(
            p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.Is<Guid>(dataId => dataId == _dataGuid),
                    It.Is<Skjema>(s => s.Melding!.NestedList!.Count == 1),
                    It.Is<Skjema?>(s => s!.Melding!.NestedList!.Count == 0),
                    null
                ),
            Times.Exactly(1)
        );
        _dataProcessorMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AddItemToNonInitializedList_ReturnsUnprocessableEntity()
    {
        // This test fails to initialize the list, thus creating an error
        // Added this test to ensure that a change in behavior (when changing json patch library)
        // is detected
        var pointer = "/melding/nested_list/0/newKey";
        var patch = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "add", "path": "{{pointer}}", "value": "newValue" }
            ]
            """
        );

        var (_, _, parsedResponse) = await CallPatchApi<ProblemDetails>(
            patch,
            null,
            HttpStatusCode.UnprocessableContent
        );

        Assert.Contains("/melding/nested_list/0/newKey", parsedResponse.Detail);

        _dataProcessorMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task InsertNonExistingFieldWithoutTest_ReturnsUnprocessableContent()
    {
        // Update data element
        var pointer = "/melding/non_existing_field";
        var patch = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "add", "path": "{{pointer}}", "value": [{"key": "newKey"}] }
            ]
            """
        );

        var (_, _, parsedResponse) = await CallPatchApi<ProblemDetails>(
            patch,
            null,
            HttpStatusCode.UnprocessableContent
        );

        Assert.Contains(
            "The JSON property 'non_existing_field' could not be mapped to any .NET member contained in type",
            parsedResponse.Detail
        );

        _dataProcessorMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SetXmlTextPropertyToEmtpy_ReturnsCorrectDataModel()
    {
        _dataProcessorMock
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<object>(),
                    It.IsAny<object?>(),
                    null
                )
            )
            .Returns(
                (Instance instance, Guid? dataGuid, object skjema, object? existingData, string language) =>
                    Task.CompletedTask
            );

        var pointer = "/melding/tag-with-attribute";
        var createFirstElementPatch = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "test", "path": "{{pointer}}", "value": null },
                { "op": "add", "path": "{{pointer}}", "value": {"value": "" } }
            ]
            """
        );

        var (_, _, firstResponse) = await CallPatchApi<DataPatchResponse>(
            createFirstElementPatch,
            null,
            HttpStatusCode.OK
        );

        var firstData = Assert.IsType<JsonElement>(firstResponse.NewDataModel);
        var emptyValue = firstData.GetProperty("melding").GetProperty("tag-with-attribute");
        Assert.Equal(JsonValueKind.Null, emptyValue.ValueKind);

        var addValuePatch = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "test", "path": "{{pointer}}", "value": {{emptyValue.GetRawText()}} },
                { "op": "replace", "path": "{{pointer}}", "value": {"value": "mySecondValue" } }
            ]
            """
        );
        var (_, _, secondResponse) = await CallPatchApi<DataPatchResponse>(addValuePatch, null, HttpStatusCode.OK);
        var secondData = Assert.IsType<JsonElement>(secondResponse.NewDataModel);
        var secondValue = secondData.GetProperty("melding").GetProperty("tag-with-attribute").GetProperty("value");
        Assert.Equal("mySecondValue", secondValue.GetString());
    }

    [Fact]
    public async Task UpdateContainerWithListProperty_ReturnsCorrectDataModel()
    {
        _dataProcessorMock
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<object>(),
                    It.IsAny<object?>(),
                    null
                )
            )
            .Returns(
                (Instance instance, Guid? dataGuid, object skjema, object? existingData, string language) =>
                    Task.CompletedTask
            );

        var pointer = "/melding/nested_list";
        var createFirstElementPatch = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "test", "path": "{{pointer}}", "value": [] },
                { "op": "add", "path": "{{pointer}}/-", "value": {"key": "myKey" } }
            ]
            """
        );

        var (_, _, firstResponse) = await CallPatchApi<DataPatchResponse>(
            createFirstElementPatch,
            null,
            HttpStatusCode.OK
        );

        var firstData = Assert.IsType<JsonElement>(firstResponse.NewDataModel);
        var firstListItem = firstData.GetProperty("melding").GetProperty("nested_list").EnumerateArray().First();
        Assert.Equal(0, firstListItem.GetProperty("values").GetArrayLength());

        var addValuePatch = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "test", "path": "{{pointer}}/0", "value": {{firstListItem.GetRawText()}} },
                { "op": "remove", "path": "{{pointer}}/0" }
            ]
            """
        );
        var (_, _, secondResponse) = await CallPatchApi<DataPatchResponse>(addValuePatch, null, HttpStatusCode.OK);
        var secondData = Assert.IsType<JsonElement>(secondResponse.NewDataModel);
        Assert.Equal(0, secondData.GetProperty("melding").GetProperty("nested_list").GetArrayLength());
    }

    [Fact]
    public async Task RemoveStringProperty_ReturnsCorrectDataModel()
    {
        _dataProcessorMock
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<object>(),
                    It.IsAny<object?>(),
                    null
                )
            )
            .Returns(
                (Instance instance, Guid? dataGuid, object skjema, object? existingData, string language) =>
                    Task.CompletedTask
            );

        var pointer = "/melding/name";
        var createFirstElementPatch = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "test", "path": "{{pointer}}", "value": null },
                { "op": "add", "path": "{{pointer}}", "value": "myValue" },
                { "op": "remove", "path": "{{pointer}}" }
            ]
            """
        );

        var (_, _, firstResponse) = await CallPatchApi<DataPatchResponse>(
            createFirstElementPatch,
            null,
            HttpStatusCode.OK
        );

        var firstData = Assert.IsType<JsonElement>(firstResponse.NewDataModel);
        var firstListItem = firstData.GetProperty("melding").GetProperty("name");
        Assert.Equal(JsonValueKind.Null, firstListItem.ValueKind);

        var addValuePatch = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "test", "path": "{{pointer}}", "value": {{firstListItem.GetRawText()}} },
                { "op": "replace", "path": "{{pointer}}", "value": "mySecondValue" }
            ]
            """
        );
        var (_, _, secondResponse) = await CallPatchApi<DataPatchResponse>(addValuePatch, null, HttpStatusCode.OK);
        var secondData = Assert.IsType<JsonElement>(secondResponse.NewDataModel);
        var secondValue = secondData.GetProperty("melding").GetProperty("name");
        Assert.Equal("mySecondValue", secondValue.GetString());
    }

    [Fact]
    public async Task SetStringPropertyToEmpty_ReturnsCorrectDataModel()
    {
        _dataProcessorMock
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<object>(),
                    It.IsAny<object?>(),
                    null
                )
            )
            .Returns(
                (Instance instance, Guid? dataGuid, object skjema, object? existingData, string language) =>
                    Task.CompletedTask
            );

        var pointer = "/melding/name";
        var createFirstElementPatch = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "test", "path": "{{pointer}}", "value": null },
                { "op": "add", "path": "{{pointer}}", "value": "" }
            ]
            """
        );

        var (_, _, firstResponse) = await CallPatchApi<DataPatchResponse>(
            createFirstElementPatch,
            null,
            HttpStatusCode.OK
        );

        var firstData = Assert.IsType<JsonElement>(firstResponse.NewDataModel);
        var firstListItem = firstData.GetProperty("melding").GetProperty("name");
        Assert.Equal(JsonValueKind.String, firstListItem.ValueKind);
        Assert.Empty(firstListItem.GetString()!);

        var addValuePatch = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "test", "path": "{{pointer}}", "value": {{firstListItem.GetRawText()}} },
                { "op": "replace", "path": "{{pointer}}", "value": "mySecondValue" }
            ]
            """
        );
        var (_, _, secondResponse) = await CallPatchApi<DataPatchResponse>(addValuePatch, null, HttpStatusCode.OK);
        var secondData = Assert.IsType<JsonElement>(secondResponse.NewDataModel);
        var secondValue = secondData.GetProperty("melding").GetProperty("name");
        Assert.Equal("mySecondValue", secondValue.GetString());
    }

    [Fact]
    public async Task SetAttributeTagPropertyToEmpty_ReturnsCorrectDataModel()
    {
        _dataProcessorMock
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<object>(),
                    It.IsAny<object?>(),
                    null
                )
            )
            .Returns(
                (Instance instance, Guid? dataGuid, object skjema, object? existingData, string language) =>
                    Task.CompletedTask
            );

        var pointer = "/melding/tag-with-attribute";
        var createFirstElementPatch = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "test", "path": "{{pointer}}", "value": null },
                { "op": "add", "path": "{{pointer}}", "value": {"value": "test" } }
            ]
            """
        );

        var (_, _, firstResponse) = await CallPatchApi<DataPatchResponse>(
            createFirstElementPatch,
            null,
            HttpStatusCode.OK
        );

        var firstData = Assert.IsType<JsonElement>(firstResponse.NewDataModel);
        var firstListItem = firstData.GetProperty("melding").GetProperty("tag-with-attribute").GetProperty("value");
        Assert.Equal(JsonValueKind.String, firstListItem.ValueKind);
        Assert.Equal("test", firstListItem.GetString());

        var addValuePatch = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "test", "path": "{{pointer}}", "value": {"orid":34730,"value":"test"} },
                { "op": "add", "path": "{{pointer}}/value", "value": "" }
            ]
            """
        );
        var (_, _, secondResponse) = await CallPatchApi<DataPatchResponse>(addValuePatch, null, HttpStatusCode.OK);
        var secondData = Assert.IsType<JsonElement>(secondResponse.NewDataModel);
        var secondValue = secondData.GetProperty("melding").GetProperty("tag-with-attribute");
        Assert.Equal(JsonValueKind.Null, secondValue.ValueKind);
    }

    [Fact]
    public async Task RowId_GetsAddedAutomatically()
    {
        var rowIdServer = Guid.NewGuid();
        var rowIdClient = Guid.NewGuid();
        _dataProcessorMock
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<object>(),
                    It.IsAny<object?>(),
                    null
                )
            )
            .Returns(
                (Instance instance, Guid? dataGuid, object data, object? existingData, string language) =>
                {
                    var model = (Skjema)data;
                    model.Melding ??= new();
                    model.Melding.SimpleList ??= new();
                    model.Melding.SimpleList.SimpleKeyvalues ??= new();
                    model.Melding.SimpleList.SimpleKeyvalues.Add(
                        new SimpleKeyvalues()
                        {
                            Key = "KeyFromServer",
                            IntValue = 321,
                            AltinnRowId = rowIdServer,
                        }
                    );
                    model.Melding.SimpleList.SimpleKeyvalues.Add(
                        new SimpleKeyvalues() { Key = "KeyFromServerWithoutRowId", IntValue = 3212 }
                    );
                    return Task.CompletedTask;
                }
            )
            .Verifiable(Times.Once);
        var patch = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "add", "path": "/melding/simple_list", "value": { "simple_keyvalues":[ { "key": "KeyFromClient", "intValue": 123, "altinnRowId": "{{rowIdClient}}" }, { "key": "KeyFromClientNoRowId", "intValue": 1234 } ] } }
            ]
            """
        );

        var (_, _, parsedResponse) = await CallPatchApi<DataPatchResponse>(patch, null, HttpStatusCode.OK);

        var newModelElement = Assert.IsType<JsonElement>(parsedResponse.NewDataModel);
        var newModel = newModelElement.Deserialize<Skjema>()!;
        Assert.Equivalent(
            new List<SimpleKeyvalues>
            {
                new()
                {
                    Key = "KeyFromClient",
                    IntValue = 123,
                    AltinnRowId = rowIdClient,
                },
                new()
                {
                    Key = "KeyFromClientNoRowId",
                    IntValue = 1234,
                    AltinnRowId = newModel.Melding!.SimpleList!.SimpleKeyvalues![1].AltinnRowId,
                },
                new()
                {
                    Key = "KeyFromServer",
                    IntValue = 321,
                    AltinnRowId = rowIdServer,
                },
                new()
                {
                    Key = "KeyFromServerWithoutRowId",
                    IntValue = 3212,
                    AltinnRowId = newModel.Melding.SimpleList.SimpleKeyvalues![3].AltinnRowId,
                },
            },
            newModel.Melding!.SimpleList!.SimpleKeyvalues,
            strict: true
        );

        _dataProcessorMock.Verify();
    }

    [Fact]
    public async Task DataReadChanges_IsPreservedWhenCallingPatch()
    {
        _dataProcessorMock
            .Setup(p => p.ProcessDataRead(It.IsAny<Instance>(), It.IsAny<Guid>(), It.IsAny<Skjema>(), LanguageConst.Nn))
            .Returns(
                (Instance instance, Guid dataGuid, Skjema skjema, string language) =>
                {
                    skjema.Melding!.Random = "randomFromDataRead";
                    return Task.CompletedTask;
                }
            )
            .Verifiable(Times.Exactly(1));
        _dataProcessorMock
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<object>(),
                    It.IsAny<object?>(),
                    null
                )
            )
            .Returns(
                (Instance instance, Guid? dataGuid, object data, object? previousData, string language) =>
                    Task.CompletedTask
            )
            .Verifiable(Times.Exactly(1));

        // call Read to get the data with changes to Melding.Random from ProcessDataRead
        var url = $"/{Org}/{App}/instances/{_instanceId}/data/{_dataGuid}?language=nn";
        OutputHelper.WriteLine($"Calling GET {url}");
        using var httpClient = GetRootedClient(Org, App);
        string token = TestAuthentication.GetUserToken(userId: UserId, InstanceOwnerPartyId);
        httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            AuthorizationSchemes.Bearer,
            token
        );
        var response = await httpClient.GetAsync(url);
        var responseString = await response.Content.ReadAsStringAsync();
        using var responseParsedRaw = JsonDocument.Parse(responseString);
        OutputHelper.WriteLine("\nResponse:");
        OutputHelper.WriteLine(JsonSerializer.Serialize(responseParsedRaw, _jsonSerializerOptions));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var responseObject = JsonSerializer.Deserialize<Skjema>(responseString, _jsonSerializerOptions)!;

        Assert.Equal("randomFromDataRead", responseObject.Melding!.Random);

        // Run a patch operation
        var patch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "test", "path": "/melding/name", "value": null },
                { "op": "replace", "path": "/melding/name", "value": "Ola Olsen" }
            ]
            """
        );
        var (_, _, parsedResponsePatch) = await CallPatchApi<DataPatchResponse>(patch, null, HttpStatusCode.OK);

        // Verify that the patch operation preserves the changes made by ProcessDataRead
        var newModelElement = Assert.IsType<JsonElement>(parsedResponsePatch.NewDataModel);
        var newModel = newModelElement.Deserialize<Skjema>()!;
        Assert.Equal("randomFromDataRead", newModel.Melding!.Random);

        _dataProcessorMock.Verify();
    }

    [Fact]
    public async Task VerifyLanguageIsPassedToDataProcessor()
    {
        _dataProcessorMock
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<object>(),
                    It.IsAny<object?>(),
                    "es"
                )
            )
            .Returns(
                (Instance instance, Guid? dataGuid, object skjema, object? existingData, string language) =>
                    Task.CompletedTask
            );

        // Update data element with language set to "es"
        var patch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/melding/name", "value": "Ola Olsen" }
            ]
            """
        );

        await CallPatchApi<DataPatchResponse>(patch, null, HttpStatusCode.OK, language: "es");

        _dataProcessorMock.Verify(
            p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.Is<Guid>(dataId => dataId == _dataGuid),
                    It.IsAny<Skjema>(),
                    It.IsAny<Skjema?>(),
                    "es"
                ),
            Times.Exactly(1)
        );
        _dataProcessorMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ValidationIssueSeverity_IsSerializedNumeric()
    {
        _dataProcessorMock
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<object>(),
                    It.IsAny<object?>(),
                    null
                )
            )
            .Returns(
                (Instance instance, Guid? dataGuid, object skjema, object? existingData, string language) =>
                    Task.CompletedTask
            );

        List<JsonPatchOperation> patch = [];
        var (_, responseString, _) = await CallPatchApi<DataPatchResponse>(patch, null, HttpStatusCode.OK);

        Assert.Contains("\"severity\":1", responseString);
    }

    [Fact]
    public async Task IgnoredValidators_NotExecuted()
    {
        // Common setup
        _dataProcessorMock
            .Setup(p =>
                p.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<object>(),
                    It.IsAny<object?>(),
                    null
                )
            )
            .Returns(
                (Instance instance, Guid? dataGuid, object skjema, object? existingData, string? language) =>
                    Task.CompletedTask
            )
            .Verifiable(Times.Exactly(2));

        // Add extra validator that should be ignored
        _formDataValidatorMock
            .Setup(fdv =>
                fdv.ValidateFormData(
                    It.IsAny<Instance>(),
                    It.IsAny<DataElement>(),
                    It.IsAny<object>(),
                    It.IsAny<string?>()
                )
            )
            .ReturnsAsync(
                new List<ValidationIssue>
                {
                    new() { Severity = ValidationIssueSeverity.Error, Description = "Ignored validator" },
                }
            )
            .Verifiable(Times.Once);
        _formDataValidatorMock.SetupGet(fdv => fdv.ValidationSource).Returns("ignored");
        _formDataValidatorMock.SetupGet(fdv => fdv.DataType).Returns("default");
        _formDataValidatorMock.SetupGet(fdv => fdv.NoIncrementalValidation).Returns(false);
        _formDataValidatorMock
            .Setup(fdv => fdv.HasRelevantChanges(It.IsAny<object>(), It.IsAny<object>()))
            .Returns(true);

        var path = "/melding/name";
        var patch = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "replace", "path": "{{path}}", "value": "Ola Olsen" }
            ]
            """
        );

        var (_, _, parsedResponse1) = await CallPatchApi<DataPatchResponse>(patch, ["ignored"], HttpStatusCode.OK);

        // Verify that no issues from the ignored validator are present
        Assert.DoesNotContain("ignored", parsedResponse1.ValidationIssues);

        var patch2 = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "test", "path": "{{path}}", "value": "Ola Olsen" },
                { "op": "replace", "path": "{{path}}", "value": "Ola Nielsen" }
            ]
            """
        );

        var (_, _, parsedResponse2) = await CallPatchApi<DataPatchResponse>(patch2, null, HttpStatusCode.OK);

        // Verify that issues from the ignored validator are present
        Assert.Equal(
            "Ignored validator",
            Assert.Single(Assert.Contains("ignored", parsedResponse2.ValidationIssues)).Description
        );

        _dataProcessorMock.Verify();
        _formDataValidatorMock.Verify();
    }

    [Fact]
    public async Task RunPatch_DeleteElementInDataProcessor_ReturnsUpdatedInstance()
    {
        var dataWriteProcessorMock = new Mock<IDataWriteProcessor>(MockBehavior.Strict);

        dataWriteProcessorMock
            .Setup(d =>
                d.ProcessDataWrite(It.IsAny<IInstanceDataMutator>(), "Task_1", It.IsAny<DataElementChanges>(), null)
            )
            .Returns(
                (IInstanceDataMutator dataMutator, string taskId, DataElementChanges changes, string? language) =>
                {
                    dataMutator.RemoveDataElement(new DataElementIdentifier(_dataGuid));
                    dataMutator.RemoveDataElement(new DataElementIdentifier(_binaryDataGuid));
                    return Task.CompletedTask;
                }
            )
            .Verifiable(Times.Once);

        OverrideServicesForThisTest = services =>
        {
            services.RemoveAll<IDataProcessor>();
            services.AddSingleton(dataWriteProcessorMock.Object);
        };

        var patch = new DataPatchRequestMultiple()
        {
            IgnoredValidators = [],
            Patches =
            [
                // new DataPatchRequestMultiple.PatchListItem(_dataGuid,
                //     JsonPatchOperation.ParseList($$"""[{ "op": "replace", "path": "{{path}}", "value": "Ola Olsen" }]"""))
            ],
        };

        var (_, _, parsedResponse) = await CallPatchMultipleApi<DataPatchResponseMultiple>(patch, HttpStatusCode.OK);

        Assert.Empty(parsedResponse.Instance.Data);
    }

    [Fact]
    public async Task Patch_WhenAProcessorReplacesTheForm_LaterProcessorsAndTheResponseUseTheReplacement()
    {
        OverrideServicesForThisTest = services =>
        {
            services.RemoveAll<IDataProcessor>();
            services.AddSingleton<IDataWriteProcessor>(new DataController_PutTests.ReplacingDataWriteProcessor());
            services.AddSingleton<IDataWriteProcessor>(new DataController_PutTests.EditingDataWriteProcessor());
        };
        var patch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/melding/name", "value": "Ola Olsen" }
            ]
            """
        );

        var (_, _, parsedResponse) = await CallPatchApi<DataPatchResponse>(patch, null, HttpStatusCode.OK);

        var newModel = Assert.IsType<JsonElement>(parsedResponse.NewDataModel).Deserialize<Skjema>();
        Assert.Equal("Replaced", newModel?.Melding?.Name);
        Assert.Equal("Edited after the replacement", newModel?.Melding?.Random);
        string stored = TestData.GetDataElementBlobContnet(Org, App, InstanceOwnerPartyId, _instanceGuid, _dataGuid);
        Assert.Contains("<name>Replaced</name>", stored);
        Assert.Contains("<random>Edited after the replacement</random>", stored);
    }

    [Fact]
    public async Task RunPatch_MutateDataInValidator_Errors()
    {
        OverrideEnvironment = "Development";
        OverrideServicesForThisTest = services =>
        {
            services.RemoveAll<IDataProcessor>();
        };
        _formDataValidatorMock.SetupGet(fdv => fdv.DataType).Returns("default");
        _formDataValidatorMock
            .Setup(fdv => fdv.HasRelevantChanges(It.IsAny<object>(), It.IsAny<object>()))
            .Returns(true);
        _formDataValidatorMock.SetupGet(fdv => fdv.NoIncrementalValidation).Returns(false);
        _formDataValidatorMock
            .Setup(v => v.ValidateFormData(It.IsAny<Instance>(), It.IsAny<DataElement>(), It.IsAny<object>(), "nb"))
            .ReturnsAsync(
                (Instance _instanceGuid, DataElement dataElement, object data, string? language) =>
                {
                    if (data is Skjema skjema)
                    {
                        skjema.Melding ??= new();
                        skjema.Melding.Name = "InvalidChangeInValidator";
                    }
                    return new List<ValidationIssue>();
                }
            )
            .Verifiable(Times.Once);

        var path = "/melding/name";
        var patch = new DataPatchRequestMultiple()
        {
            IgnoredValidators = [],
            Patches =
            [
                new DataPatchRequestMultiple.PatchListItem(
                    _dataGuid,
                    JsonPatchOperation.ParseList(
                        $$"""
                        [
                            { "op": "test", "path": "{{path}}", "value": null }
                        ]
                        """
                    )
                ),
            ],
        };

        var url = $"/{Org}/{App}/instances/{_instanceId}/data?language=nb";

        var action = async () =>
        {
            using var updateDataElementContent = JsonContent.Create(patch);
            await GetClient().PatchAsync(url, updateDataElementContent);
        };
        // Not sure why the exception propagates out of the api call in WebApplicationFactory.
        Assert.Contains("changed by validators", (await Assert.ThrowsAnyAsync<Exception>(action)).Message);
    }

    private sealed class ConcurrentPatchDataWriteProcessor(ApiTestStorageMetadata storageMetadata) : IDataWriteProcessor
    {
        private readonly TaskCompletionSource _firstUnitOfWorkReady = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private readonly TaskCompletionSource _bothUnitsOfWorkReady = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private int _invocationCount;

        public Task FirstUnitOfWorkReady => _firstUnitOfWorkReady.Task;

        public async Task ProcessDataWrite(
            IInstanceDataMutator instanceDataMutator,
            string taskId,
            DataElementChanges changes,
            string? language
        )
        {
            int invocation = Interlocked.Increment(ref _invocationCount);
            switch (invocation)
            {
                case 1:
                    _firstUnitOfWorkReady.TrySetResult();
                    await _bothUnitsOfWorkReady.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    break;
                case 2:
                    _bothUnitsOfWorkReady.TrySetResult();
                    await storageMetadata
                        .WaitForFirstAggregateMutation(CancellationToken.None)
                        .WaitAsync(TimeSpan.FromSeconds(10));
                    break;
                default:
                    throw new InvalidOperationException("Expected exactly two concurrent units of work.");
            }
        }
    }

    ~DataControllerPatchTests()
    {
        _client?.Dispose();
    }
}
