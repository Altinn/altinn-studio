using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Altinn.App.Api.Models;
using Altinn.App.Api.Tests.Data;
using Altinn.App.Api.Tests.Data.apps.tdd.contributer_restriction.models;
using Altinn.App.Api.Tests.Mocks;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Features.FileAnalysis;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Features.Validation;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Infrastructure.Clients.Storage;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Notifications.Future;
using Altinn.App.Core.Models.Process;
using Altinn.App.Core.Models.Validation;
using Altinn.App.Tests.Common.Mocks;
using Altinn.Authorization.ABAC.Xacml.JsonProfile;
using Altinn.Common.PEP.Interfaces;
using Altinn.Platform.Profile.Models;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using App.IntegrationTests.Mocks.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

public class InstancesController_PostNewInstanceTests : ApiTestBase
{
    private readonly Mock<IDataProcessor> _dataProcessor = new();

    public InstancesController_PostNewInstanceTests(ITestOutputHelper outputHelper)
        : base(outputHelper)
    {
        OverrideServicesForAllTests = (services) =>
        {
            services.AddSingleton(_dataProcessor.Object);
        };
    }

    [Fact]
    public async Task PostNewInstanceWithContent_FailsWhenDataTypeSpecifiesNotFirstTask()
    {
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        HttpClient client = GetRootedClient(org, app);
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        // Create instance data
        using var content = new MultipartFormDataContent();
        content.Add(
            new ByteArrayContent([1, 2, 5]) { Headers = { ContentType = new MediaTypeHeaderValue("image/png") } },
            name: "task2DataType"
        );

        // Create instance
        var createResponse = await client.PostAsync(
            $"{org}/{app}/instances/?instanceOwnerPartyId={instanceOwnerPartyId}",
            content
        );
        var createResponseContent = await createResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(createResponseContent);
        Assert.Equal(HttpStatusCode.Conflict, createResponse.StatusCode);

        // This asserts on the current behavior. Next version might use the `StartEvent` when posting a multipart instance creation
        Assert.Contains(
            "Data element of type task2DataType can only be modified in Task_2 (current task Task_1)",
            createResponseContent
        );
    }

    [Fact]
    public async Task PostNewInstanceWithContent_ValidFilename_Succeeds()
    {
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        string filename = "validfile.png";
        var storage = CreateStorageInterceptor(org, app);
        using var storageInvoker = new HttpMessageInvoker(storage);
        RouteStorageRequestsToFileBackedInterceptor(org, app, storage, storageInvoker);

        OverrideServicesForThisTest = services =>
        {
            UseHttpDataClient(services);
            ReplaceProcessEngineForStorePartsTest(services);
            services.AddTransient<IFileAnalyzer, FilenameAnalyzerStub>();
            services.AddTransient<IFileValidator, FilenameValidatorStub>();
        };

        HttpClient client = GetRootedClient(org, app);
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        // Create instance data with valid filename
        using var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent([1, 2, 5]);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        fileContent.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
        {
            Name = "\"specificFileType\"",
            FileName = $"\"{filename}\"",
        };
        content.Add(fileContent);

        // Create instance
        var createResponse = await client.PostAsync(
            $"{org}/{app}/instances/?instanceOwnerPartyId={instanceOwnerPartyId}",
            content
        );
        var createResponseContent = await createResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(createResponseContent);

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        var createResponseParsed = JsonSerializer.Deserialize<Instance>(createResponseContent, JsonSerializerOptions)!;
        var instanceId = createResponseParsed.Id;

        // Verify the file data element was created - filename validation passed
        var dataElement = Assert.Single(createResponseParsed.Data, d => d.DataType == "specificFileType");
        Assert.Equal("image/png", dataElement.ContentType);
        TestData.DeleteInstanceAndData(org, app, instanceId);
    }

    [Fact]
    public async Task PostNewInstanceWithContent_InvalidFilename_Fails()
    {
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        string filename = "malicious.exe";

        OverrideServicesForThisTest = services =>
        {
            services.AddTransient<IFileAnalyzer, FilenameAnalyzerStub>();
            services.AddTransient<IFileValidator, FilenameValidatorStub>();
        };

        HttpClient client = GetRootedClient(org, app);
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        // Create instance data with filename that has disallowed extension
        using var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent([1, 2, 5]);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        fileContent.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
        {
            Name = "\"specificFileType\"",
            FileName = $"\"{filename}\"",
        };
        content.Add(fileContent);

        // Create instance
        var createResponse = await client.PostAsync(
            $"{org}/{app}/instances/?instanceOwnerPartyId={instanceOwnerPartyId}",
            content
        );
        var createResponseContent = await createResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(createResponseContent);

        Assert.Equal(HttpStatusCode.BadRequest, createResponse.StatusCode);
        Assert.Contains("Invalid filename", createResponseContent);
    }

    [Fact]
    public async Task PostNewInstanceWithContent_EnsureDataIsPresent()
    {
        // Setup test data
        string testName = nameof(PostNewInstanceWithContent_EnsureDataIsPresent);
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        var storage = CreateStorageInterceptor(org, app);
        using var storageInvoker = new HttpMessageInvoker(storage);
        RouteStorageRequestsToFileBackedInterceptor(org, app, storage, storageInvoker);
        OverrideServicesForThisTest = services =>
        {
            UseHttpDataClient(services);
            ReplaceProcessEngineForStorePartsTest(services);
        };
        HttpClient client = GetRootedClient(org, app);
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        // Create instance data
        using var content = new MultipartFormDataContent();
        content.Add(
            new StringContent(
                $$$"""<Skjema><melding><name>{{{testName}}}</name></melding></Skjema>""",
                Encoding.UTF8,
                "application/xml"
            ),
            "default"
        );
        content.Add(
            new ByteArrayContent([1, 2, 4]) { Headers = { ContentType = new MediaTypeHeaderValue("application/pdf") } },
            name: "9edd53de-f46f-40a1-bb4d-3efb93dc113d"
        );
        content.Add(
            new ByteArrayContent([1, 2, 5]) { Headers = { ContentType = new MediaTypeHeaderValue("image/png") } },
            name: "specificFileType"
        );

        // Create instance
        var createResponse = await client.PostAsync(
            $"{org}/{app}/instances/?instanceOwnerPartyId={instanceOwnerPartyId}",
            content
        );
        var createResponseContent = await createResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var createResponseParsed = JsonSerializer.Deserialize<Instance>(createResponseContent, JsonSerializerOptions)!;

        // Verify Data id
        Assert.Equal(3, createResponseParsed.Data.Count);

        // Verify stored data
        var instanceId = createResponseParsed.Id;
        var dataGuid = createResponseParsed.Data.Single(x => x.DataType == "default").Id;
        var readDataElementResponse = await client.GetAsync($"/{org}/{app}/instances/{instanceId}/data/{dataGuid}");
        Assert.Equal(HttpStatusCode.OK, readDataElementResponse.StatusCode);
        var readDataElementResponseContent = await readDataElementResponse.Content.ReadAsStringAsync();
        var readDataElementResponseParsed = JsonSerializer.Deserialize<Skjema>(readDataElementResponseContent)!;
        Assert.Equal(testName, readDataElementResponseParsed.Melding!.Name);
        // Calculations run on the data elements an instance is created with
        Assert.Equal($"Hello {testName}", readDataElementResponseParsed.Melding.CalculatedFixedValue);

        // Verify specific file types
        var specificFileType = createResponseParsed.Data.Single(d => d.DataType == "specificFileType");
        Assert.Equal("image/png", specificFileType.ContentType);
        var pdfContent = await client.GetByteArrayAsync(
            $"/{org}/{app}/instances/{instanceId}/data/{specificFileType.Id}"
        );
        Assert.Equal(new byte[] { 1, 2, 5 }, pdfContent);

        var pdfElement = createResponseParsed.Data.Single(d => d.ContentType == "application/pdf");
        Assert.Equal("9edd53de-f46f-40a1-bb4d-3efb93dc113d", pdfElement.DataType);
        var pngContent = await client.GetByteArrayAsync($"/{org}/{app}/instances/{instanceId}/data/{pdfElement.Id}");
        Assert.Equal(new byte[] { 1, 2, 4 }, pngContent);

        TestData.DeleteInstanceAndData(org, app, instanceId);
    }

    [Fact]
    public async Task PostNewInstance_WithEmailUser_ShouldCreateInstanceAndNotFail()
    {
        // Setup test data
        string org = "tdd";
        string app = "contributer-restriction";
        using HttpClient client = GetRootedOrgClient(org, app);

        // Create instance data
        var body = $$"""
                {
                    "instanceOwner": {
                        "username": "post@altinn.no"
                    }
                }
            """;
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync($"{org}/{app}/instances", content);

        var responseContent = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(responseContent);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var instance = JsonSerializer.Deserialize<Instance>(responseContent, JsonSerializerOptions);
        Assert.NotNull(instance);
        Assert.Equal("epost:post@altinn.no", instance.InstanceOwner.Username);
    }

    [Theory]
    [ClassData(typeof(TestAuthentication.AllTokens))]
    public async Task PostNewInstance_Simplified(TestJwtToken token)
    {
        // Setup test data
        string org = "tdd";
        string app = "permissive-app";
        int instanceOwnerPartyId = token.PartyId;
        OverrideServicesForThisTest = services =>
        {
            services.AddTelemetrySink(
                additionalActivitySources: source => source.Name == "Microsoft.AspNetCore",
                additionalMeters: source => source.Name == "Microsoft.AspNetCore.Hosting",
                filterMetrics: metric => metric.Name == "http.server.request.duration"
            );
        };

        using HttpClient client = GetRootedClient(org, app, includeTraceContext: true);

        var (createResponseParsed, _) = await InstancesControllerFixture.CreateInstanceSimplified(
            org,
            app,
            instanceOwnerPartyId,
            client,
            token.Token
        );
        var instanceId = createResponseParsed.Id;
        Assert.Single(createResponseParsed.Data);

        // Verify stored data
        var dataGuid = createResponseParsed.Data.First().Id;
        var readDataElementResponse = await client.GetAsync($"/{org}/{app}/instances/{instanceId}/data/{dataGuid}");
        Assert.Equal(HttpStatusCode.OK, readDataElementResponse.StatusCode);
        var readDataElementResponseContent = await readDataElementResponse.Content.ReadAsStringAsync();
        var readDataElementResponseParsed = JsonSerializer.Deserialize<Skjema>(readDataElementResponseContent)!;
        Assert.Null(readDataElementResponseParsed.Melding);
        TestData.DeleteInstanceAndData(org, app, instanceId);

        await Verify(await GetTelemetrySnapshot(numberOfActivities: 2, numberOfMetrics: 2))
            .ScrubInstance<KeyValuePair<string, object?>>(kvp => kvp.Key == "url.path")
            .UseTextForParameters(token.Type.ToString());
    }

    [Fact]
    public async Task PostNewInstance_Simplified_With_Prefill()
    {
        // Setup test data
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        HttpClient client = GetRootedClient(org, app);
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);

        var prefill = new Dictionary<string, string> { { "melding.name", "TestName" } };
        var (createResponseParsed, _) = await InstancesControllerFixture.CreateInstanceSimplified(
            org,
            app,
            instanceOwnerPartyId,
            client,
            token,
            prefill
        );
        var instanceId = createResponseParsed.Id;
        Assert.Single(createResponseParsed.Data);
        var dataGuid = createResponseParsed.Data.First().Id;

        // Verify stored data
        var readDataElementResponse = await client.GetAsync($"/{org}/{app}/instances/{instanceId}/data/{dataGuid}");
        Assert.Equal(HttpStatusCode.OK, readDataElementResponse.StatusCode);
        var readDataElementResponseContent = await readDataElementResponse.Content.ReadAsStringAsync();
        var readDataElementResponseParsed = JsonSerializer.Deserialize<Skjema>(readDataElementResponseContent)!;
        Assert.NotNull(readDataElementResponseParsed.Melding);
        Assert.Equal("TestName", readDataElementResponseParsed.Melding.Name);
        TestData.DeleteInstanceAndData(org, app, instanceId);
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData(null, "nn")]
    public async Task PostNewInstance_Simplified_TaskStartGetsTheLanguageTheUserChose_OrTheirProfileLanguage(
        string? language,
        string expected
    )
    {
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        var taskStart = new LanguageCapturingTaskStartHandler();
        OverrideServicesForThisTest = services => services.AddSingleton<IOnTaskStartingHandler>(taskStart);
        using HttpClient client = GetRootedClient(org, app);
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);

        var (instance, _) = await InstancesControllerFixture.CreateInstanceSimplified(
            org,
            app,
            instanceOwnerPartyId,
            client,
            token,
            language: language
        );

        // The task start runs in a workflow-engine callback; user 1337's profile language is nn.
        Assert.Equal(expected, taskStart.Language);
        TestData.DeleteInstanceAndData(org, app, instance.Id);
    }

    [Theory]
    [InlineData("en", "Task_1")]
    [InlineData(null, "Task_Other")]
    public async Task PostNewInstance_Simplified_StartGatewayRoutesOnTheLanguageTheUserChose_OrTheirProfileLanguage(
        string? language,
        string expectedTask
    )
    {
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        string bpmn = await File.ReadAllTextAsync(
            Path.Join(TestData.GetApplicationDirectory(org, app), "config/process/process.bpmn")
        );
        bpmn = bpmn.Replace(
            "sourceRef=\"StartEvent_1\" targetRef=\"Task_1\"",
            "sourceRef=\"StartEvent_1\" targetRef=\"Gateway_Start\"",
            StringComparison.Ordinal
        );
        // No branch matches nb, so a gateway evaluated without the user's language fails the instantiation.
        bpmn = bpmn.Replace(
            "</bpmn:process>",
            """
            <bpmn:exclusiveGateway id="Gateway_Start">
              <bpmn:incoming>SequenceFlow_1n56yn5</bpmn:incoming>
              <bpmn:outgoing>Flow_en</bpmn:outgoing>
              <bpmn:outgoing>Flow_nn</bpmn:outgoing>
            </bpmn:exclusiveGateway>
            <bpmn:task id="Task_Other" name="Other">
              <bpmn:incoming>Flow_nn</bpmn:incoming>
              <bpmn:extensionElements><altinn:taskExtension><altinn:taskType>data</altinn:taskType></altinn:taskExtension></bpmn:extensionElements>
            </bpmn:task>
            <bpmn:sequenceFlow id="Flow_en" sourceRef="Gateway_Start" targetRef="Task_1">
              <bpmn:conditionExpression>["equals", ["language"], "en"]</bpmn:conditionExpression>
            </bpmn:sequenceFlow>
            <bpmn:sequenceFlow id="Flow_nn" sourceRef="Gateway_Start" targetRef="Task_Other">
              <bpmn:conditionExpression>["equals", ["language"], "nn"]</bpmn:conditionExpression>
            </bpmn:sequenceFlow>
            </bpmn:process>
            """,
            StringComparison.Ordinal
        );
        var processClient = new Mock<IProcessClient>(MockBehavior.Strict);
        processClient
            .Setup(p => p.GetProcessDefinition())
            .Returns(() => new MemoryStream(Encoding.UTF8.GetBytes(bpmn)));
        OverrideServicesForThisTest = services => services.AddSingleton(processClient.Object);
        using HttpClient client = GetRootedClient(org, app);
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);

        var (instance, _) = await InstancesControllerFixture.CreateInstanceSimplified(
            org,
            app,
            instanceOwnerPartyId,
            client,
            token,
            language: language
        );

        // User 1337's profile language is nn.
        Assert.Equal(expectedTask, instance.Process.CurrentTask.ElementId);
        TestData.DeleteInstanceAndData(org, app, instance.Id);
    }

    [Fact]
    public async Task PostNewInstance_Simplified_TaskStartActsForTheUserWithTheirProfile()
    {
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        var taskStart = new ProfileCapturingTaskStartHandler();
        OverrideServicesForThisTest = services =>
            services.AddSingleton<IOnTaskStartingHandler>(sp =>
            {
                taskStart.AuthenticationContext = sp.GetRequiredService<IAuthenticationContext>();
                return taskStart;
            });
        using HttpClient client = GetRootedClient(org, app);
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);

        var (instance, _) = await InstancesControllerFixture.CreateInstanceSimplified(
            org,
            app,
            instanceOwnerPartyId,
            client,
            token
        );

        // The task start runs in a workflow-engine callback, where the app acts for the user who instantiated.
        Assert.Equal(1337, taskStart.Profile?.UserId);
        TestData.DeleteInstanceAndData(org, app, instance.Id);
    }

    private sealed class ProfileCapturingTaskStartHandler : IOnTaskStartingHandler
    {
        public IAuthenticationContext? AuthenticationContext { get; set; }

        public UserProfile? Profile { get; private set; }

        public bool ShouldRunForTask(string taskId) => true;

        public async Task<HandlerResult> Execute(OnTaskStartingContext context)
        {
            var app = Assert.IsType<Authenticated.App>(AuthenticationContext!.Current);
            Profile = await Assert.IsType<InitiatingClient.User>(app.OnBehalfOf).LookupProfile();
            return HandlerResult.Success();
        }
    }

    private sealed class LanguageCapturingTaskStartHandler : IOnTaskStartingHandler
    {
        public string? Language { get; private set; }

        public bool ShouldRunForTask(string taskId) => true;

        public Task<HandlerResult> Execute(OnTaskStartingContext context)
        {
            Language = context.InstanceDataMutator.Language;
            return Task.FromResult<HandlerResult>(HandlerResult.Success());
        }
    }

    [Fact]
    public async Task PostNewInstance_Simplified_DeletesCreatedInstanceWhenWorkflowIsNotAccepted()
    {
        string org = "tdd";
        string app = "permissive-app";
        int instanceOwnerPartyId = 501337;
        using HttpClient client = GetRootedClient(
            org,
            app,
            configureServices: services =>
            {
                services.RemoveAll<IWorkflowEngineClient>();
                services.AddSingleton<IWorkflowEngineClient>(
                    new RejectingWorkflowEngineClient(HttpStatusCode.TooManyRequests)
                );
            }
        );
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        var body = $$"""
                {
                    "instanceOwner": {
                        "partyId": "{{instanceOwnerPartyId}}"
                    }
                }
            """;
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        using HttpResponseMessage createResponse = await client.PostAsync($"{org}/{app}/instances/create", content);
        string createResponseContent = await createResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(createResponseContent);

        createResponse.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        using JsonDocument document = JsonDocument.Parse(createResponseContent);
        JsonElement root = document.RootElement;
        root.GetProperty("status").GetInt32().Should().Be(StatusCodes.Status500InternalServerError);
        root.GetProperty("title").GetString().Should().Be("Instance initialization failed.");
        root.GetProperty("detail")
            .GetString()
            .Should()
            .Contain("The created instance was deleted, so the client can safely retry instance creation.");
        root.TryGetProperty("technicalDetail", out _).Should().BeFalse();
        root.GetProperty("initializationState").GetString().Should().Be("workflowNotAccepted");
        root.GetProperty("instanceDeleted").GetBoolean().Should().BeTrue();
        root.GetProperty("recommendedAction").GetString().Should().Be("retryInstanceCreation");
        // Literal, not Kind.ToString(), so an enum rename is caught as a wire-contract break.
        root.GetProperty("workflowSubmissionFailureKind").GetString().Should().Be("notAccepted");
        root.GetProperty("workflowSubmissionStatusCode").GetInt32().Should().Be(StatusCodes.Status429TooManyRequests);
        root.GetProperty("workflowCollectionKey").GetString().Should().NotBeNullOrWhiteSpace();

        string instanceId = root.GetProperty("instanceId").GetString()!;
        string[] instanceIdParts = instanceId.Split('/');
        Guid instanceGuid = Guid.Parse(instanceIdParts[1]);
        Instance storedInstance = await TestData.GetInstance(org, app, instanceOwnerPartyId, instanceGuid);
        storedInstance.Status?.IsHardDeleted.Should().BeTrue();

        TestData.DeleteInstanceAndData(org, app, instanceId);
    }

    [Fact]
    public async Task PostNewInstance_Simplified_EnqueueConflictRetainsInstanceAndRequiresInspection()
    {
        string org = "tdd";
        string app = "permissive-app";
        int instanceOwnerPartyId = 501337;
        using HttpClient client = GetRootedClient(
            org,
            app,
            configureServices: services =>
            {
                services.RemoveAll<IWorkflowEngineClient>();
                services.AddSingleton<IWorkflowEngineClient>(
                    new RejectingWorkflowEngineClient(HttpStatusCode.Conflict)
                );
            }
        );
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        using var content = new StringContent(
            $$"""
            {
              "instanceOwner": {
                "partyId": "{{instanceOwnerPartyId}}"
              }
            }
            """,
            Encoding.UTF8,
            "application/json"
        );

        using HttpResponseMessage createResponse = await client.PostAsync($"{org}/{app}/instances/create", content);
        string createResponseContent = await createResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(createResponseContent);

        createResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using JsonDocument document = JsonDocument.Parse(createResponseContent);
        JsonElement root = document.RootElement;
        root.GetProperty("status").GetInt32().Should().Be(StatusCodes.Status409Conflict);
        root.GetProperty("title").GetString().Should().Be("Instance initialization failed.");
        root.GetProperty("initializationState").GetString().Should().Be("workflowNotAccepted");
        root.GetProperty("instanceDeleted").GetBoolean().Should().BeFalse();
        root.GetProperty("recommendedAction").GetString().Should().Be("inspectInstance");
        root.GetProperty("workflowSubmissionFailureKind").GetString().Should().Be("notAccepted");
        root.GetProperty("workflowSubmissionStatusCode").GetInt32().Should().Be(StatusCodes.Status409Conflict);
        root.TryGetProperty("resumeEndpoint", out _).Should().BeFalse();

        string instanceId = root.GetProperty("instanceId").GetString()!;
        Guid instanceGuid = Guid.Parse(instanceId.Split('/')[1]);
        Instance storedInstance = await TestData.GetInstance(org, app, instanceOwnerPartyId, instanceGuid);
        storedInstance.Status?.IsHardDeleted.Should().NotBe(true);

        TestData.DeleteInstanceAndData(org, app, instanceId);
    }

    [Fact]
    public async Task PostNewInstance_Simplified_WhenTheWorkflowThatCreatesTheInstanceFails_DeletesTheInstance()
    {
        string org = "tdd";
        string app = "permissive-app";
        int instanceOwnerPartyId = 501337;
        var workflowEngineClient = new AcceptedFailingWorkflowEngineClient();
        using HttpClient client = GetRootedClient(
            org,
            app,
            configureServices: services =>
            {
                services.RemoveAll<IWorkflowEngineClient>();
                services.AddSingleton<IWorkflowEngineClient>(workflowEngineClient);
            }
        );
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        var body = $$"""
                {
                    "instanceOwner": {
                        "partyId": "{{instanceOwnerPartyId}}"
                    }
                }
            """;
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        using HttpResponseMessage createResponse = await client.PostAsync($"{org}/{app}/instances/create", content);
        string createResponseContent = await createResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(createResponseContent);

        createResponse.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        using JsonDocument document = JsonDocument.Parse(createResponseContent);
        JsonElement root = document.RootElement;
        root.GetProperty("status").GetInt32().Should().Be(StatusCodes.Status500InternalServerError);
        root.GetProperty("title").GetString().Should().Be("Instance initialization failed.");
        root.GetProperty("detail").GetString().Should().Contain("Runtime deleted the instance");
        root.TryGetProperty("technicalDetail", out _).Should().BeFalse();
        root.GetProperty("initializationState").GetString().Should().Be("workflowFailed");
        root.GetProperty("workflowAccepted").GetBoolean().Should().BeTrue();
        root.GetProperty("instanceDeleted").GetBoolean().Should().BeTrue();
        root.GetProperty("recommendedAction").GetString().Should().Be("retryInstanceCreation");
        root.TryGetProperty("resumeEndpoint", out _).Should().BeFalse();
        JsonElement workflowFailure = root.GetProperty("workflowFailure");
        workflowFailure.GetProperty("kind").GetString().Should().Be("stepFailed");
        workflowFailure.GetProperty("stepOperationId").GetString().Should().Be("StartTask");
        workflowFailure
            .GetProperty("lastError")
            .GetProperty("message")
            .GetString()
            .Should()
            .Be("Simulated workflow callback failure.");

        string? instanceId = root.GetProperty("instanceId").GetString();
        Assert.NotNull(instanceId);
        Guid instanceGuid = Guid.Parse(instanceId.Split('/')[1]);
        Instance storedInstance = await TestData.GetInstance(org, app, instanceOwnerPartyId, instanceGuid);
        storedInstance.Status?.IsHardDeleted.Should().BeTrue();
        workflowEngineClient.Abandoned.Should().BeTrue();

        TestData.DeleteInstanceAndData(org, app, instanceId);
    }

    [Fact]
    public async Task PostNewInstance_Simplified_WhenTheFailedWorkflowCannotBeRead_KeepsTheInstanceAndPointsToResume()
    {
        string org = "tdd";
        string app = "permissive-app";
        int instanceOwnerPartyId = 501337;
        using HttpClient client = GetRootedClient(
            org,
            app,
            configureServices: services =>
            {
                services.RemoveAll<IWorkflowEngineClient>();
                services.AddSingleton<IWorkflowEngineClient>(
                    new AcceptedFailingWorkflowEngineClient { WorkflowReadFails = true }
                );
            }
        );
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        var body = $$"""
                {
                    "instanceOwner": {
                        "partyId": "{{instanceOwnerPartyId}}"
                    }
                }
            """;
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        using HttpResponseMessage createResponse = await client.PostAsync($"{org}/{app}/instances/create", content);
        string createResponseContent = await createResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(createResponseContent);

        createResponse.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        using JsonDocument document = JsonDocument.Parse(createResponseContent);
        JsonElement root = document.RootElement;
        root.GetProperty("detail").GetString().Should().Contain("Runtime did not delete the instance");
        root.GetProperty("initializationState").GetString().Should().Be("workflowFailed");
        root.GetProperty("instanceDeleted").GetBoolean().Should().BeFalse();
        root.GetProperty("recommendedAction").GetString().Should().Be("resumeCurrentTask");

        string? instanceId = root.GetProperty("instanceId").GetString();
        Assert.NotNull(instanceId);
        Guid instanceGuid = Guid.Parse(instanceId.Split('/')[1]);
        root.GetProperty("resumeEndpoint")
            .GetProperty("path")
            .GetString()
            .Should()
            .Be($"/{org}/{app}/instances/{instanceOwnerPartyId}/{instanceGuid}/process/resume");
        Instance storedInstance = await TestData.GetInstance(org, app, instanceOwnerPartyId, instanceGuid);
        storedInstance.Status?.IsHardDeleted.Should().NotBe(true);

        TestData.DeleteInstanceAndData(org, app, instanceId);
    }

    [Fact]
    public async Task PostNewInstance_Simplified_WhenTheInstanceIsNotCreatedInTime_CancelsTheWorkflowAndDeletesTheInstance()
    {
        string org = "tdd";
        string app = "permissive-app";
        int instanceOwnerPartyId = 501337;
        Guid workflowId = Guid.NewGuid();
        var workflowEngineService = new Mock<IWorkflowEngineService>();
        workflowEngineService
            .Setup(x =>
                x.EnqueueAndWaitForInitialProcessState(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageVersionMetadata>(),
                    It.IsAny<ProcessStateChange>(),
                    It.IsAny<string?>(),
                    It.IsAny<bool>(),
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<InstantiationNotification?>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                (
                    Instance instance,
                    StorageVersionMetadata versions,
                    ProcessStateChange _,
                    string? _,
                    bool _,
                    Dictionary<string, string>? _,
                    InstantiationNotification? _,
                    string? _,
                    CancellationToken _
                ) =>
                    Task.FromResult(
                        new ProcessNextWorkflowResult(
                            instance,
                            versions,
                            new ProcessNextWorkflowFailure(
                                new WorkflowFailure
                                {
                                    Kind = WorkflowFailureKind.Timeout,
                                    WorkflowId = workflowId,
                                    StepOperationId = "CommonTaskInitialization",
                                },
                                ProcessStateCommitted: false
                            ),
                            UnfinishedCreationWorkflowId: workflowId
                        )
                    )
            );
        bool canceled = false;
        var workflowEngineClient = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        workflowEngineClient
            .Setup(x => x.GetWorkflow($"{org}/{app}", workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
                new WorkflowStatusResponse
                {
                    DatabaseId = workflowId,
                    OperationId = "Process next: StartEvent_1 -> Task_1",
                    IdempotencyKey = "creation",
                    Namespace = $"{org}/{app}",
                    CreatedAt = DateTimeOffset.UtcNow,
                    OverallStatus = canceled ? PersistentItemStatus.Canceled : PersistentItemStatus.Requeued,
                    Role = WorkflowRole.Primary,
                    Steps = [],
                }
            );
        workflowEngineClient
            .Setup(x => x.CancelWorkflow($"{org}/{app}", workflowId, It.IsAny<CancellationToken>()))
            .Callback(() => canceled = true)
            .ReturnsAsync(new CancelWorkflowResponse(workflowId, DateTimeOffset.UtcNow, true));
        workflowEngineClient
            .Setup(x => x.AbandonWorkflow($"{org}/{app}", workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(workflowId, DateTimeOffset.UtcNow));
        using HttpClient client = GetRootedClient(
            org,
            app,
            configureServices: services =>
            {
                services.RemoveAll<IWorkflowEngineService>();
                services.AddSingleton(workflowEngineService.Object);
                services.RemoveAll<IWorkflowEngineClient>();
                services.AddSingleton(workflowEngineClient.Object);
            }
        );
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        var body = $$"""
                {
                    "instanceOwner": {
                        "partyId": "{{instanceOwnerPartyId}}"
                    }
                }
            """;
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        using HttpResponseMessage createResponse = await client.PostAsync($"{org}/{app}/instances/create", content);
        string createResponseContent = await createResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(createResponseContent);

        createResponse.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        using JsonDocument document = JsonDocument.Parse(createResponseContent);
        JsonElement root = document.RootElement;
        root.GetProperty("status").GetInt32().Should().Be(StatusCodes.Status500InternalServerError);
        root.GetProperty("detail").GetString().Should().Contain("gave the creation up and deleted the instance");
        root.GetProperty("initializationState").GetString().Should().Be("workflowTimedOut");
        root.GetProperty("instanceDeleted").GetBoolean().Should().BeTrue();
        root.GetProperty("recommendedAction").GetString().Should().Be("retryInstanceCreation");
        root.GetProperty("workflowFailure").GetProperty("kind").GetString().Should().Be("timeout");
        root.TryGetProperty("resumeEndpoint", out _).Should().BeFalse();

        string? instanceId = root.GetProperty("instanceId").GetString();
        Assert.NotNull(instanceId);
        Guid instanceGuid = Guid.Parse(instanceId.Split('/')[1]);
        Instance storedInstance = await TestData.GetInstance(org, app, instanceOwnerPartyId, instanceGuid);
        storedInstance.Status?.IsHardDeleted.Should().BeTrue();
        canceled.Should().BeTrue();
        workflowEngineClient.Verify(
            x => x.AbandonWorkflow($"{org}/{app}", workflowId, It.IsAny<CancellationToken>()),
            Times.Once
        );

        TestData.DeleteInstanceAndData(org, app, instanceId);
    }

    [Fact]
    public async Task PostNewInstance_Simplified_WhenAnotherRequestMovedTheProcessBeforeTheWorkflowWasEnqueued_KeepsTheInstance()
    {
        string org = "tdd";
        string app = "permissive-app";
        int instanceOwnerPartyId = 501337;
        Guid workflowId = Guid.NewGuid();
        StorageVersionMetadata? enqueuedWith = null;
        var workflowEngineService = new Mock<IWorkflowEngineService>();
        workflowEngineService
            .Setup(x =>
                x.EnqueueAndWaitForInitialProcessState(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageVersionMetadata>(),
                    It.IsAny<ProcessStateChange>(),
                    It.IsAny<string?>(),
                    It.IsAny<bool>(),
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<InstantiationNotification?>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                (
                    Instance instance,
                    StorageVersionMetadata versions,
                    ProcessStateChange _,
                    string? _,
                    bool _,
                    Dictionary<string, string>? _,
                    InstantiationNotification? _,
                    string? _,
                    CancellationToken _
                ) =>
                {
                    enqueuedWith = versions;
                    return Task.FromResult(
                        new ProcessNextWorkflowResult(
                            instance,
                            versions,
                            new ProcessNextWorkflowFailure(
                                new WorkflowFailure
                                {
                                    Kind = WorkflowFailureKind.Timeout,
                                    WorkflowId = workflowId,
                                    StepOperationId = "AcquireProcessingStatus",
                                },
                                ProcessStateCommitted: false
                            ),
                            UnfinishedCreationWorkflowId: workflowId
                        )
                    );
                }
            );
        var workflowEngineClient = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        workflowEngineClient
            .Setup(x => x.GetWorkflow($"{org}/{app}", workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
                new WorkflowStatusResponse
                {
                    DatabaseId = workflowId,
                    OperationId = "Process next: StartEvent_1 -> Task_1",
                    IdempotencyKey = "creation",
                    Namespace = $"{org}/{app}",
                    CreatedAt = DateTimeOffset.UtcNow,
                    OverallStatus = PersistentItemStatus.Canceled,
                    Role = WorkflowRole.Primary,
                    Steps = [],
                }
            );
        StorageVersionMetadata? created = null;
        using HttpClient client = GetRootedClient(
            org,
            app,
            configureServices: services =>
            {
                services.RemoveAll<IWorkflowEngineService>();
                services.AddSingleton(workflowEngineService.Object);
                services.RemoveAll<IWorkflowEngineClient>();
                services.AddSingleton(workflowEngineClient.Object);
                services.RemoveAll<IInstanceClientWithStorageMetadata>();
                services.AddTransient<IInstanceClientWithStorageMetadata>(sp => new AdvancingInstanceClient(
                    (IInstanceClientWithStorageMetadata)sp.GetRequiredService<IInstanceClient>(),
                    versions => created = versions
                ));
            }
        );
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        var body = $$"""
                {
                    "instanceOwner": {
                        "partyId": "{{instanceOwnerPartyId}}"
                    }
                }
            """;
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        using HttpResponseMessage createResponse = await client.PostAsync($"{org}/{app}/instances/create", content);
        string createResponseContent = await createResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(createResponseContent);

        createResponse.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        using JsonDocument document = JsonDocument.Parse(createResponseContent);
        JsonElement root = document.RootElement;
        root.GetProperty("initializationState").GetString().Should().Be("workflowTimedOut");
        root.GetProperty("instanceDeleted").GetBoolean().Should().BeFalse();
        root.GetProperty("recommendedAction").GetString().Should().Be("inspectInstance");
        root.TryGetProperty("resumeEndpoint", out _).Should().BeFalse();

        Assert.NotNull(created);
        Assert.NotNull(enqueuedWith);
        Assert.NotNull(created.ProcessStateVersion);
        Assert.Equal(created.ProcessStateVersion, enqueuedWith.ProcessStateVersion);
        string? instanceId = root.GetProperty("instanceId").GetString();
        Assert.NotNull(instanceId);
        Guid instanceGuid = Guid.Parse(instanceId.Split('/')[1]);
        Instance storedInstance = await TestData.GetInstance(org, app, instanceOwnerPartyId, instanceGuid);
        storedInstance.Status?.IsHardDeleted.Should().NotBe(true);
        storedInstance.Process.CurrentTask.ElementId.Should().Be("Task_Other");

        TestData.DeleteInstanceAndData(org, app, instanceId);
    }

    [Fact]
    public async Task PostNewInstance_Simplified_WhenTheInstanceIsReleasedButStorageRefusesTheDelete_SaysThatTheInstanceMustBeDeleted()
    {
        string org = "tdd";
        string app = "permissive-app";
        int instanceOwnerPartyId = 501337;
        Guid workflowId = Guid.NewGuid();
        StorageVersionMetadata? enqueuedWith = null;
        var workflowEngineService = new Mock<IWorkflowEngineService>();
        workflowEngineService
            .Setup(x =>
                x.EnqueueAndWaitForInitialProcessState(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageVersionMetadata>(),
                    It.IsAny<ProcessStateChange>(),
                    It.IsAny<string?>(),
                    It.IsAny<bool>(),
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<InstantiationNotification?>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                (
                    Instance instance,
                    StorageVersionMetadata versions,
                    ProcessStateChange _,
                    string? _,
                    bool _,
                    Dictionary<string, string>? _,
                    InstantiationNotification? _,
                    string? _,
                    CancellationToken _
                ) =>
                {
                    enqueuedWith = versions;
                    return Task.FromResult(
                        new ProcessNextWorkflowResult(
                            instance,
                            versions,
                            new ProcessNextWorkflowFailure(
                                new WorkflowFailure
                                {
                                    Kind = WorkflowFailureKind.Timeout,
                                    WorkflowId = workflowId,
                                    StepOperationId = "AcquireProcessingStatus",
                                },
                                ProcessStateCommitted: false
                            ),
                            UnfinishedCreationWorkflowId: workflowId
                        )
                    );
                }
            );
        var workflowEngineClient = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        workflowEngineClient
            .Setup(x => x.GetWorkflow($"{org}/{app}", workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
                new WorkflowStatusResponse
                {
                    DatabaseId = workflowId,
                    OperationId = "Process next: StartEvent_1 -> Task_1",
                    IdempotencyKey = "creation",
                    Namespace = $"{org}/{app}",
                    CreatedAt = DateTimeOffset.UtcNow,
                    OverallStatus = PersistentItemStatus.Canceled,
                    Role = WorkflowRole.Primary,
                    Steps =
                    [
                        new StepStatusResponse
                        {
                            OperationId = ProcessingStatusAcquirer.Key,
                            ProcessingOrder = 0,
                            Command = new StepStatusResponse.CommandDetails { Type = "app" },
                            Status = PersistentItemStatus.Completed,
                            RetryCount = 0,
                        },
                    ],
                }
            );
        workflowEngineClient
            .Setup(x => x.AbandonWorkflow($"{org}/{app}", workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(workflowId, DateTimeOffset.UtcNow));
        StorageVersionMetadata? created = null;
        using HttpClient client = GetRootedClient(
            org,
            app,
            configureServices: services =>
            {
                services.RemoveAll<IWorkflowEngineService>();
                services.AddSingleton(workflowEngineService.Object);
                services.RemoveAll<IWorkflowEngineClient>();
                services.AddSingleton(workflowEngineClient.Object);
                services.RemoveAll<IInstanceClientWithStorageMetadata>();
                services.AddTransient<IInstanceClientWithStorageMetadata>(sp => new AdvancingInstanceClient(
                    (IInstanceClientWithStorageMetadata)sp.GetRequiredService<IInstanceClient>(),
                    versions => created = versions,
                    process => process.Status = ProcessStatus.Processing
                ));
                services.RemoveAll<IInstanceMutationClient>();
                services.AddTransient<IInstanceMutationClient>(sp => new DeleteRefusingMutationClient(
                    (IInstanceMutationClient)sp.GetRequiredService<IDataClient>()
                ));
            }
        );
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        var body = $$"""
                {
                    "instanceOwner": {
                        "partyId": "{{instanceOwnerPartyId}}"
                    }
                }
            """;
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        using HttpResponseMessage createResponse = await client.PostAsync($"{org}/{app}/instances/create", content);
        string createResponseContent = await createResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(createResponseContent);

        createResponse.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        using JsonDocument document = JsonDocument.Parse(createResponseContent);
        JsonElement root = document.RootElement;
        root.GetProperty("initializationState").GetString().Should().Be("workflowTimedOut");
        root.GetProperty("instanceDeleted").GetBoolean().Should().BeFalse();
        root.GetProperty("recommendedAction").GetString().Should().Be("inspectInstance");
        root.TryGetProperty("resumeEndpoint", out _).Should().BeFalse();
        root.GetProperty("detail").GetString().Should().Contain("The workflow may no longer hold the instance");

        Assert.NotNull(created);
        Assert.NotNull(enqueuedWith);
        Assert.NotNull(created.ProcessStateVersion);
        Assert.Equal(created.ProcessStateVersion, enqueuedWith.ProcessStateVersion);
        string? instanceId = root.GetProperty("instanceId").GetString();
        Assert.NotNull(instanceId);
        Guid instanceGuid = Guid.Parse(instanceId.Split('/')[1]);
        Instance storedInstance = await TestData.GetInstance(org, app, instanceOwnerPartyId, instanceGuid);
        storedInstance.Status?.IsHardDeleted.Should().NotBe(true);
        storedInstance.Process.Status.Should().Be(ProcessStatus.Idle);
        workflowEngineClient.Verify(
            x => x.AbandonWorkflow($"{org}/{app}", workflowId, It.IsAny<CancellationToken>()),
            Times.Once
        );

        TestData.DeleteInstanceAndData(org, app, instanceId);
    }

    [Fact]
    public async Task PostNewInstance_Simplified_WhenTheWorkflowStoppedAfterItCreatedTheInstance_KeepsTheInstanceAndPointsToResume()
    {
        string org = "tdd";
        string app = "permissive-app";
        int instanceOwnerPartyId = 501337;
        Guid workflowId = Guid.NewGuid();
        var workflowEngineService = new Mock<IWorkflowEngineService>();
        workflowEngineService
            .Setup(x =>
                x.EnqueueAndWaitForInitialProcessState(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageVersionMetadata>(),
                    It.IsAny<ProcessStateChange>(),
                    It.IsAny<string?>(),
                    It.IsAny<bool>(),
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<InstantiationNotification?>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                (
                    Instance instance,
                    StorageVersionMetadata versions,
                    ProcessStateChange _,
                    string? _,
                    bool _,
                    Dictionary<string, string>? _,
                    InstantiationNotification? _,
                    string? _,
                    CancellationToken _
                ) =>
                    Task.FromResult(
                        new ProcessNextWorkflowResult(
                            instance,
                            versions,
                            new ProcessNextWorkflowFailure(
                                new WorkflowFailure
                                {
                                    Kind = WorkflowFailureKind.Timeout,
                                    WorkflowId = workflowId,
                                    StepOperationId = "ReleaseProcessingStatus",
                                },
                                ProcessStateCommitted: true
                            ),
                            UnfinishedCreationWorkflowId: workflowId
                        )
                    )
            );
        var workflowEngineClient = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        workflowEngineClient
            .Setup(x => x.GetWorkflow($"{org}/{app}", workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
                new WorkflowStatusResponse
                {
                    DatabaseId = workflowId,
                    OperationId = "Process next: StartEvent_1 -> Task_1",
                    IdempotencyKey = "creation",
                    Namespace = $"{org}/{app}",
                    CreatedAt = DateTimeOffset.UtcNow,
                    OverallStatus = PersistentItemStatus.Failed,
                    Role = WorkflowRole.Primary,
                    Steps =
                    [
                        new StepStatusResponse
                        {
                            OperationId = "ReleaseProcessingStatus",
                            ProcessingOrder = 0,
                            Command = new StepStatusResponse.CommandDetails { Type = "app" },
                            Status = PersistentItemStatus.Completed,
                            RetryCount = 0,
                        },
                        new StepStatusResponse
                        {
                            OperationId = "EnqueueAuxiliaryWorkflows",
                            ProcessingOrder = 1,
                            Command = new StepStatusResponse.CommandDetails { Type = "app" },
                            Status = PersistentItemStatus.Failed,
                            RetryCount = 0,
                        },
                    ],
                }
            );
        using HttpClient client = GetRootedClient(
            org,
            app,
            configureServices: services =>
            {
                services.RemoveAll<IWorkflowEngineService>();
                services.AddSingleton(workflowEngineService.Object);
                services.RemoveAll<IWorkflowEngineClient>();
                services.AddSingleton(workflowEngineClient.Object);
            }
        );
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        var body = $$"""
                {
                    "instanceOwner": {
                        "partyId": "{{instanceOwnerPartyId}}"
                    }
                }
            """;
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        using HttpResponseMessage createResponse = await client.PostAsync($"{org}/{app}/instances/create", content);
        string createResponseContent = await createResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(createResponseContent);

        createResponse.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        using JsonDocument document = JsonDocument.Parse(createResponseContent);
        JsonElement root = document.RootElement;
        root.GetProperty("initializationState").GetString().Should().Be("workflowFailed");
        root.GetProperty("recommendedAction").GetString().Should().Be("resumeCurrentTask");
        root.TryGetProperty("instanceDeleted", out _).Should().BeFalse();

        string instanceId = root.GetProperty("instanceId").GetString()!;
        Guid instanceGuid = Guid.Parse(instanceId.Split('/')[1]);
        root.GetProperty("resumeEndpoint")
            .GetProperty("path")
            .GetString()
            .Should()
            .Be($"/{org}/{app}/instances/{instanceOwnerPartyId}/{instanceGuid}/process/resume");
        Instance storedInstance = await TestData.GetInstance(org, app, instanceOwnerPartyId, instanceGuid);
        storedInstance.Status?.IsHardDeleted.Should().NotBe(true);

        TestData.DeleteInstanceAndData(org, app, instanceId);
    }

    [Fact]
    public async Task PostNewInstance_Simplified_WhenTheWaitTimesOut_AnswersWithAnError()
    {
        string org = "tdd";
        string app = "permissive-app";
        int instanceOwnerPartyId = 501337;
        var workflowEngineService = new Mock<IWorkflowEngineService>();
        workflowEngineService
            .Setup(x =>
                x.EnqueueAndWaitForInitialProcessState(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageVersionMetadata>(),
                    It.IsAny<ProcessStateChange>(),
                    It.IsAny<string?>(),
                    It.IsAny<bool>(),
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<InstantiationNotification?>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                (
                    Instance instance,
                    StorageVersionMetadata versions,
                    ProcessStateChange _,
                    string? _,
                    bool _,
                    Dictionary<string, string>? _,
                    InstantiationNotification? _,
                    string? _,
                    CancellationToken _
                ) =>
                    Task.FromResult(
                        new ProcessNextWorkflowResult(
                            instance,
                            versions,
                            new ProcessNextWorkflowFailure(
                                new WorkflowFailure { Kind = WorkflowFailureKind.Timeout },
                                ProcessStateCommitted: false
                            )
                        )
                    )
            );
        using HttpClient client = GetRootedClient(
            org,
            app,
            configureServices: services =>
            {
                services.RemoveAll<IWorkflowEngineService>();
                services.AddSingleton(workflowEngineService.Object);
            }
        );
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        var body = $$"""
                {
                    "instanceOwner": {
                        "partyId": "{{instanceOwnerPartyId}}"
                    }
                }
            """;
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        using HttpResponseMessage createResponse = await client.PostAsync($"{org}/{app}/instances/create", content);
        string createResponseContent = await createResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(createResponseContent);

        createResponse.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        using JsonDocument document = JsonDocument.Parse(createResponseContent);
        JsonElement root = document.RootElement;
        root.GetProperty("status").GetInt32().Should().Be(StatusCodes.Status500InternalServerError);
        root.GetProperty("detail").GetString().Should().Contain("runs none of it after its deadline");
        root.GetProperty("initializationState").GetString().Should().Be("workflowNotFinished");
        root.GetProperty("workflowAccepted").GetBoolean().Should().BeTrue();
        root.GetProperty("recommendedAction").GetString().Should().Be("inspectInstance");
        root.GetProperty("workflowFailure").GetProperty("kind").GetString().Should().Be("timeout");
        root.TryGetProperty("resumeEndpoint", out _).Should().BeFalse();

        string instanceId = root.GetProperty("instanceId").GetString()!;
        Guid instanceGuid = Guid.Parse(instanceId.Split('/')[1]);
        Instance storedInstance = await TestData.GetInstance(org, app, instanceOwnerPartyId, instanceGuid);
        storedInstance.Status?.IsHardDeleted.Should().NotBe(true);

        TestData.DeleteInstanceAndData(org, app, instanceId);
    }

    [Theory]
    [InlineData(
        "INVALID XML",
        "There is an error in XML document (1, 1). Data at the root level is invalid. Line 1, position 1."
    )]
    [InlineData(
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><Skjema><melding><name>Test</name></melding>",
        "There is an error in XML document (1, 83). Unexpected end of file has occurred. The following elements are not closed: Skjema. Line 1, position 83."
    )]
    [InlineData(
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><WrongRoot><melding><name>Test</name></melding></WrongRoot>",
        "There is an error in XML document (1, 40). <WrongRoot xmlns=''> was not expected."
    )] // Wrong root element
    [InlineData(
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><Skjema xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\"><melding><name>Per Olsen</name><random>afdetsd</random><tags>ddd</tags><toggle>invalid boolean</toggle></melding></Skjema>",
        "There is an error in XML document (1, 251). The string 'invalid boolean' is not a valid Boolean value."
    )] // Invalid value for boolean
    public async Task PostNewInstanceWithInvalidData_EnsureInvalidResponse(
        string invalidXml,
        string expectedDescription
    )
    {
        // Setup test data
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;

        OverrideServicesForThisTest = services =>
        {
            services.AddTelemetrySink(additionalActivitySources: source => source.Name == "Microsoft.AspNetCore");
        };
        HttpClient client = GetRootedClient(org, app);
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        // Create instance data
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(invalidXml, System.Text.Encoding.UTF8, "application/xml"), "default");

        // Create instance
        var createResponse = await client.PostAsync(
            $"{org}/{app}/instances/?instanceOwnerPartyId={instanceOwnerPartyId}",
            content
        );
        var createResponseContent = await createResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(createResponseContent);

        Assert.Equal(HttpStatusCode.BadRequest, createResponse.StatusCode);
        Assert.Contains("Failed to deserialize XML", createResponseContent);
        var responseObject = System.Text.Json.JsonSerializer.Deserialize<ProblemDetails>(createResponseContent);
        Assert.Equal("Failed to deserialize XML", responseObject?.Title);
        Assert.Equal(expectedDescription, responseObject?.Detail);
        Assert.Equal(StatusCodes.Status400BadRequest, responseObject?.Status);

        var telemetrySnapshot = await GetTelemetrySnapshot(numberOfActivities: 1, numberOfMetrics: 0);

        var activity = Assert.Single(
            telemetrySnapshot.Activities!,
            a => a.Name == "SerializationService.DeserializeXml"
        );
        var activityEvent = Assert.Single(activity.Events, e => e.Name == "exception");
        var tag = Assert.Single(activityEvent.Tags, t => t.Key == "exception.type");
        Assert.Equal("System.InvalidOperationException", tag.Value);
    }

    [Fact]
    public async Task PostNewInstanceWithWrongPartname_EnsureBadRequest()
    {
        // Setup test data
        string testName = nameof(PostNewInstanceWithWrongPartname_EnsureBadRequest);
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        HttpClient client = GetRootedClient(org, app);
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        // Create instance data
        using var content = new MultipartFormDataContent();
        content.Add(
            new StringContent(
                $$$"""<Skjema><melding><name>{{{testName}}}</name></melding></Skjema>""",
                System.Text.Encoding.UTF8,
                "application/xml"
            ),
            "wrongName"
        );

        // Create instance
        var createResponse = await client.PostAsync(
            $"{org}/{app}/instances/?instanceOwnerPartyId={instanceOwnerPartyId}",
            content
        );
        var createResponseContent = await createResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, createResponse.StatusCode);
        Assert.Contains(
            "Multipart section named, 'wrongName' does not correspond to an element",
            createResponseContent
        );
    }

    [Fact]
    public async Task InstationAllowedByOrg_Returns_Forbidden_For_user()
    {
        // Setup test data
        string testName = nameof(InstationAllowedByOrg_Returns_Forbidden_For_user);
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        OverrideServicesForThisTest = services =>
            services.AddSingleton(
                AppFilesMutationHook.ApplicationMetadata(app => app.DisallowUserInstantiation = true)
            );
        HttpClient client = GetRootedClient(org, app);
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        // Create instance data
        using var content = new MultipartFormDataContent();
        content.Add(
            new StringContent(
                $$$"""<Skjema><melding><name>{{{testName}}}</name></melding></Skjema>""",
                System.Text.Encoding.UTF8,
                "application/xml"
            ),
            "default"
        );

        // Create instance
        var createResponse = await client.PostAsync(
            $"{org}/{app}/instances/?instanceOwnerPartyId={instanceOwnerPartyId}",
            content
        );
        var createResponseContent = await createResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Forbidden, createResponse.StatusCode);
    }

    [Fact]
    public async Task PostNewInstanceWithInstanceTemplate()
    {
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        int userId = 1337;
        using HttpClient client = GetRootedUserClient(org, app, userId, instanceOwnerPartyId);

        using var content = JsonContent.Create(
            new Instance() { InstanceOwner = new InstanceOwner() { PartyId = instanceOwnerPartyId.ToString() } }
        );

        var response = await client.PostAsync($"{org}/{app}/instances", content);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var responseContent = await response.Content.ReadAsStringAsync();
        var instance = JsonSerializer.Deserialize<Instance>(responseContent, JsonSerializerOptions);
        Assert.NotNull(instance);
        Assert.NotNull(instance.Id);
        Assert.NotEmpty(instance.Id);

        TestData.DeleteInstanceAndData(org, app, instance.Id);
    }

    [Fact]
    public async Task PostNewInstanceWithInstanceTemplateString()
    {
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        // Get an org token
        // (to avoid issues with read status being set when initialized by normal users)
        using HttpClient client = GetRootedOrgClient(org, app, serviceOwnerOrg: org);

        using var content = new StringContent(
            $$"""
            {
                "instanceOwner": {
                    "partyId": {{instanceOwnerPartyId}}
                },
                "status": {
                    "readStatus": "UpdatedSinceLastReview",
                    "substatus": {
                        "label": "min label",
                        "description": "min beskrivelse"
                    }
                }
            }
            """,
            Encoding.UTF8,
            "application/json"
        );

        var response = await client.PostAsync($"{org}/{app}/instances", content);
        var responseContent = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(responseContent);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var instance = JsonSerializer.Deserialize<Instance>(responseContent, JsonSerializerOptions)!;
        Assert.NotNull(instance);
        Assert.NotEmpty(instance.Id);
        Assert.NotNull(instance.Status);
        Assert.Equal(ReadStatus.UpdatedSinceLastReview, instance.Status.ReadStatus);
        Assert.NotNull(instance.Status.Substatus);
        Assert.Equal("min label", instance.Status.Substatus!.Label);
        Assert.Equal("min beskrivelse", instance.Status.Substatus!.Description);

        TestData.DeleteInstanceAndData(org, app, instance.Id);
    }

    [Fact]
    public async Task PostNewInstanceWithMissingTemplate()
    {
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        int userId = 1337;
        using HttpClient client = GetRootedUserClient(org, app, userId, instanceOwnerPartyId);

        using var content = new ByteArrayContent([])
        {
            Headers = { ContentType = new MediaTypeHeaderValue("application/json") },
        };

        var response = await client.PostAsync(
            $"{org}/{app}/instances?instanceOwnerPartyId={instanceOwnerPartyId}",
            content
        );
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var responseContent = await response.Content.ReadAsStringAsync();
        var instance = JsonSerializer.Deserialize<Instance>(responseContent, JsonSerializerOptions);
        Assert.NotNull(instance);
        Assert.NotNull(instance.Id);
        Assert.NotEmpty(instance.Id);

        TestData.DeleteInstanceAndData(org, app, instance.Id);
    }

    [Fact]
    public async Task InstationAllowedByOrg_Returns_Forbidden_For_User_SimplifiedEndpoint()
    {
        // Setup test data
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        OverrideServicesForThisTest = services =>
            services.AddSingleton(
                AppFilesMutationHook.ApplicationMetadata(app => app.DisallowUserInstantiation = true)
            );
        HttpClient client = GetRootedClient(org, app);
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: instanceOwnerPartyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        // Create instance data
        var body = $$"""
                {
                    "prefill": {},
                    "instanceOwner": {
                        "partyId": "{{instanceOwnerPartyId}}"
                    }
                }
            """;
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        // Create instance
        var createResponse = await client.PostAsync($"{org}/{app}/instances/create", content);
        Assert.Equal(HttpStatusCode.Forbidden, createResponse.StatusCode);
    }

    [Fact]
    public async Task InstantiationAllowedByOrg_Returns_Ok_For_User_When_Copying_SimplifiedEndpoint()
    {
        var pdfMock = new Mock<IPdfGeneratorClient>(MockBehavior.Strict);
        pdfMock
            .Setup(p =>
                p.GeneratePdf(
                    It.IsAny<Uri>(),
                    It.IsAny<string?>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(Array.Empty<byte>());

        // Setup test data
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        OverrideServicesForThisTest = services =>
        {
            services.AddSingleton(pdfMock.Object);
            services.AddSingleton(
                AppFilesMutationHook.ApplicationMetadata(app => app.DisallowUserInstantiation = true)
            );
        };
        HttpClient client = GetRootedClient(org, app);

        string orgToken = TestAuthentication.GetServiceOwnerToken("405003309", org: "tdd");
        string userToken = TestAuthentication.GetUserToken(1337, 501337);

        var (sourceInstance, _) = await InstancesControllerFixture.CreateInstanceSimplified(
            org,
            app,
            instanceOwnerPartyId,
            client,
            orgToken
        );
        Assert.Single(sourceInstance.Data);
        var dataGuid = sourceInstance.Data.First().Id;
        var patch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/melding", "value": {"name": "Ola Olsen"} }
            ]
            """
        );
        await UpdateInstanceData(org, app, client, userToken, sourceInstance.Id, dataGuid, patch);
        await CompleteInstance(org, app, client, userToken, sourceInstance.Id);

        // Verify Data id
        var sourceInstanceId = sourceInstance.Id;

        // Copy instance
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            AuthorizationSchemes.Bearer,
            userToken
        );

        // Create instance data
        var body = $$"""
                {
                    "prefill": {},
                    "instanceOwner": {
                        "partyId": "{{instanceOwnerPartyId}}"
                    },
                    "sourceInstanceId": "{{sourceInstanceId}}"
                }
            """;
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        // Create copy instance
        var createResponse = await client.PostAsync($"{org}/{app}/instances/create", content);
        var createResponseContent = await createResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        TestData.DeleteInstanceAndData(org, app, sourceInstance.Id);

        var createResponseParsed = JsonSerializer.Deserialize<Instance>(createResponseContent, JsonSerializerOptions);
        if (createResponseParsed is not null)
        {
            TestData.DeleteInstanceAndData(org, app, createResponseParsed.Id);
        }
    }

    [Fact]
    public async Task CopyInstance_WhenValidatorReadsStaleSourceContent_ReturnsConflictProblemDetails()
    {
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        var storageMetadata = new ApiTestStorageMetadata();
        var copyInstanceValidatorMock = new Mock<ICopyInstanceValidator>();
        var pdpMock = new Mock<IPDP>();
        pdpMock
            .Setup(pdp => pdp.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XacmlJsonResponse { Response = [new XacmlJsonResult { Decision = "Permit" }] });
        copyInstanceValidatorMock
            .Setup(validator => validator.Validate(It.IsAny<IInstanceDataAccessor>()))
            .Returns(
                async (IInstanceDataAccessor sourceData) =>
                {
                    DataElement dataElement = Assert.Single(
                        sourceData.Instance.Data,
                        element => element.DataType == "default"
                    );
                    _ = await sourceData.GetFormData(new DataElementIdentifier(Guid.Parse(dataElement.Id)));
                    return null;
                }
            );
        OverrideServicesForThisTest = services =>
        {
            services.Replace(ServiceDescriptor.Singleton(storageMetadata));
            services.AddSingleton(copyInstanceValidatorMock.Object);
            services.RemoveAll<IPDP>();
            services.AddSingleton(pdpMock.Object);
        };
        using HttpClient client = GetRootedClient(org, app);
        string orgToken = TestAuthentication.GetServiceOwnerToken("405003309", org: org);
        string userToken = TestAuthentication.GetUserToken(1337, instanceOwnerPartyId);

        var (sourceInstance, _) = await InstancesControllerFixture.CreateInstanceSimplified(
            org,
            app,
            instanceOwnerPartyId,
            client,
            orgToken
        );

        try
        {
            DataElement dataElement = Assert.Single(sourceInstance.Data, element => element.DataType == "default");
            var patch = JsonPatchOperation.ParseList(
                """
                [
                    { "op": "replace", "path": "/melding", "value": {"name": "Ola Olsen"} }
                ]
                """
            );
            await UpdateInstanceData(org, app, client, userToken, sourceInstance.Id, dataElement.Id, patch);
            await CompleteInstance(org, app, client, userToken, sourceInstance.Id);

            var sourceIdentifier = new InstanceIdentifier(sourceInstance.Id);
            storageMetadata.BumpDataElementBeforeNextContentRead(sourceIdentifier, Guid.Parse(dataElement.Id));
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                AuthorizationSchemes.Bearer,
                userToken
            );

            using HttpResponseMessage response = await client.GetAsync(
                $"/{org}/{app}/legacy/instances/{sourceIdentifier.InstanceOwnerPartyId}/{sourceIdentifier.InstanceGuid}/copy"
            );
            string responseContent = await response.Content.ReadAsStringAsync();
            OutputHelper.WriteLine(responseContent);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            ProblemDetails? problemDetails = JsonSerializer.Deserialize<ProblemDetails>(
                responseContent,
                JsonSerializerOptions
            );
            Assert.NotNull(problemDetails);
            Assert.Equal(StatusCodes.Status409Conflict, problemDetails.Status);
            Assert.Equal("Data element content conflict", problemDetails.Title);
            Assert.Contains(dataElement.Id, problemDetails.Detail, StringComparison.Ordinal);
            Assert.Contains(
                "Reload the instance data and retry the request.",
                problemDetails.Detail,
                StringComparison.Ordinal
            );
            copyInstanceValidatorMock.Verify(
                validator => validator.Validate(It.IsAny<IInstanceDataAccessor>()),
                Times.Once
            );
        }
        finally
        {
            TestData.DeleteInstanceAndData(org, app, sourceInstance.Id);
        }
    }

    [Fact]
    public async Task CopyInstance_CopyInstanceValidator_Returns_Forbidden_When_Validation_Fails()
    {
        var pdfMock = new Mock<IPdfGeneratorClient>(MockBehavior.Strict);
        pdfMock
            .Setup(p => p.GeneratePdf(It.IsAny<Uri>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<byte>());

        var copyInstanceValidatorMock = new Mock<ICopyInstanceValidator>();
        copyInstanceValidatorMock
            .Setup(v => v.Validate(It.IsAny<IInstanceDataAccessor>()))
            .ReturnsAsync(
                new InstantiationValidationResult
                {
                    Valid = false,
                    Message = "Copy validation failed for test purposes",
                }
            );

        // Setup test data
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        OverrideServicesForThisTest = services =>
        {
            services.AddSingleton(pdfMock.Object);
            services.AddSingleton(copyInstanceValidatorMock.Object);
        };
        HttpClient client = GetRootedClient(org, app);

        string orgToken = TestAuthentication.GetServiceOwnerToken("405003309", org: "tdd");
        string userToken = TestAuthentication.GetUserToken(1337, 501337);

        // Create source instance
        var (sourceInstance, _) = await InstancesControllerFixture.CreateInstanceSimplified(
            org,
            app,
            instanceOwnerPartyId,
            client,
            orgToken
        );
        Assert.Single(sourceInstance.Data);
        var dataGuid = sourceInstance.Data.First().Id;
        var patch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/melding", "value": {"name": "Ola Olsen"} }
            ]
            """
        );
        await UpdateInstanceData(org, app, client, userToken, sourceInstance.Id, dataGuid, patch);
        await CompleteInstance(org, app, client, userToken, sourceInstance.Id);

        var sourceInstanceId = sourceInstance.Id;

        // Attempt to copy instance with validation error
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            AuthorizationSchemes.Bearer,
            userToken
        );

        var body = $$"""
                {
                    "prefill": {},
                    "instanceOwner": {
                        "partyId": "{{instanceOwnerPartyId}}"
                    },
                    "sourceInstanceId": "{{sourceInstanceId}}"
                }
            """;
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        // Create copy instance - should fail
        var createResponse = await client.PostAsync($"{org}/{app}/instances/create", content);
        var createResponseContent = await createResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(createResponseContent);

        Assert.Equal(HttpStatusCode.Forbidden, createResponse.StatusCode);
        Assert.Contains("Copy validation failed for test purposes", createResponseContent);

        // Verify the validator was called
        copyInstanceValidatorMock.Verify(v => v.Validate(It.IsAny<IInstanceDataAccessor>()), Times.Once);

        TestData.DeleteInstanceAndData(org, app, sourceInstance.Id);
    }

    [Fact]
    public async Task CopyInstance_LegacyEndpoint_CopyInstanceValidator_Returns_Html_When_Browser_Prefers_Html()
    {
        var pdfMock = new Mock<IPdfGeneratorClient>(MockBehavior.Strict);
        pdfMock
            .Setup(p => p.GeneratePdf(It.IsAny<Uri>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<byte>());

        var copyInstanceValidatorMock = new Mock<ICopyInstanceValidator>();
        copyInstanceValidatorMock
            .Setup(v => v.Validate(It.IsAny<IInstanceDataAccessor>()))
            .ReturnsAsync(
                new InstantiationValidationResult
                {
                    Valid = false,
                    Message = "Copy validation failed for <test> purposes",
                }
            );

        // The test app policy does not grant users "read" on archived instances, so permit everything here.
        var pdpMock = new Mock<IPDP>();
        pdpMock
            .Setup(p => p.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>()))
            .ReturnsAsync(() => new XacmlJsonResponse { Response = [new XacmlJsonResult { Decision = "Permit" }] });
        pdpMock
            .Setup(p => p.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new XacmlJsonResponse { Response = [new XacmlJsonResult { Decision = "Permit" }] });

        // Setup test data
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        OverrideServicesForThisTest = services =>
        {
            services.AddSingleton(pdfMock.Object);
            services.AddSingleton(copyInstanceValidatorMock.Object);
            services.AddSingleton(pdpMock.Object);
        };
        HttpClient client = GetRootedClient(org, app);

        string orgToken = TestAuthentication.GetServiceOwnerToken("405003309", org: "tdd");
        string userToken = TestAuthentication.GetUserToken(1337, 501337);

        // Create source instance
        var (sourceInstance, _) = await InstancesControllerFixture.CreateInstanceSimplified(
            org,
            app,
            instanceOwnerPartyId,
            client,
            orgToken
        );
        Assert.Single(sourceInstance.Data);
        var dataGuid = sourceInstance.Data.First().Id;
        var patch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/melding", "value": {"name": "Ola Olsen"} }
            ]
            """
        );
        await UpdateInstanceData(org, app, client, userToken, sourceInstance.Id, dataGuid, patch);
        await CompleteInstance(org, app, client, userToken, sourceInstance.Id);

        // Attempt to copy the instance like a browser navigating from the message box would
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            AuthorizationSchemes.Bearer,
            userToken
        );
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"{org}/{app}/legacy/instances/{sourceInstance.Id}/copy"
        );
        request.Headers.Accept.ParseAdd(
            "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,*/*;q=0.8"
        );

        using var response = await client.SendAsync(request);
        var responseContent = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(responseContent);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("<!DOCTYPE html>", responseContent);
        Assert.Contains("Copy validation failed for &lt;test&gt; purposes", responseContent);

        copyInstanceValidatorMock.Verify(v => v.Validate(It.IsAny<IInstanceDataAccessor>()), Times.Once);

        TestData.DeleteInstanceAndData(org, app, sourceInstance.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyInstance_SimplifiedEndpoint_CopiesConfiguredValuesFromSource(bool dueBeforeInRequest)
    {
        var pdfMock = new Mock<IPdfGeneratorClient>(MockBehavior.Strict);
        pdfMock
            .Setup(p => p.GeneratePdf(It.IsAny<Uri>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<byte>());

        // Setup test data
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        DateTime dueBefore = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
        DateTime requestDueBefore = new(2027, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        OverrideServicesForThisTest = services =>
        {
            services.AddSingleton(pdfMock.Object);
            services.AddSingleton(
                AppFilesMutationHook.ApplicationMetadata(app =>
                {
                    app.CopyInstanceSettings!.IncludeDueBefore = true;
                    app.CopyInstanceSettings.IncludedDataValues = ["appVersion", "customerId"];
                    app.CopyInstanceSettings.IncludedPresentationTexts = ["name", "Navn"];
                })
            );
        };
        HttpClient client = GetRootedClient(org, app);

        string orgToken = TestAuthentication.GetServiceOwnerToken("405003309", org: "tdd");
        string userToken = TestAuthentication.GetUserToken(1337, 501337);

        // Create source instance with a due date
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            AuthorizationSchemes.Bearer,
            orgToken
        );
        var sourceBody = $$"""
                {
                    "prefill": {},
                    "instanceOwner": {
                        "partyId": "{{instanceOwnerPartyId}}"
                    },
                    "dueBefore": "{{dueBefore:O}}"
                }
            """;
        using var sourceContent = new StringContent(sourceBody, Encoding.UTF8, "application/json");
        using var sourceResponse = await client.PostAsync($"{org}/{app}/instances/create", sourceContent);
        var sourceResponseContent = await sourceResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, sourceResponse.StatusCode);
        var sourceInstance = JsonSerializer.Deserialize<InstanceResponse>(sourceResponseContent, JsonSerializerOptions);
        Assert.NotNull(sourceInstance);
        Assert.Equal(dueBefore, sourceInstance.DueBefore);

        // Set values on the source instance that are not derived from the form data
        var instanceClient = Services.GetRequiredService<IInstanceClient>();
        Guid sourceInstanceGuid = Guid.Parse(sourceInstance.Id.Split("/")[1]);
        await instanceClient.UpdateDataValues(
            instanceOwnerPartyId,
            sourceInstanceGuid,
            new DataValues
            {
                Values = new Dictionary<string, string>
                {
                    ["appVersion"] = "1.2.3",
                    ["customerId"] = "42",
                    ["notCopied"] = "secret",
                },
            }
        );
        await instanceClient.UpdatePresentationTexts(
            instanceOwnerPartyId,
            sourceInstanceGuid,
            new PresentationTexts
            {
                Texts = new Dictionary<string, string> { ["name"] = "Ola Olsen", ["notCopied"] = "secret" },
            }
        );

        Assert.Single(sourceInstance.Data);
        var dataGuid = sourceInstance.Data.First().Id;
        var patch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/melding", "value": {"name": "Ola Olsen"} }
            ]
            """
        );
        await UpdateInstanceData(org, app, client, userToken, sourceInstance.Id, dataGuid, patch);

        // "Navn" is derived from melding.name through presentationFields, so the copy must recalculate it from the
        // copied form data instead of keeping the stale value on the source
        await instanceClient.UpdatePresentationTexts(
            instanceOwnerPartyId,
            sourceInstanceGuid,
            new PresentationTexts { Texts = new Dictionary<string, string> { ["Navn"] = "Stale name" } }
        );
        await CompleteInstance(org, app, client, userToken, sourceInstance.Id);

        // Copy instance
        string dueBeforeProperty = dueBeforeInRequest ? $",\"dueBefore\": \"{requestDueBefore:O}\"" : "";
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            AuthorizationSchemes.Bearer,
            userToken
        );
        var body = $$"""
                {
                    "prefill": {},
                    "instanceOwner": {
                        "partyId": "{{instanceOwnerPartyId}}"
                    },
                    "sourceInstanceId": "{{sourceInstance.Id}}"{{dueBeforeProperty}}
                }
            """;
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var createResponse = await client.PostAsync($"{org}/{app}/instances/create", content);
        var createResponseContent = await createResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(createResponseContent);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        var copiedInstance = JsonSerializer.Deserialize<InstanceResponse>(createResponseContent, JsonSerializerOptions);
        Assert.NotNull(copiedInstance);
        Assert.NotEqual(sourceInstance.Id, copiedInstance.Id);
        Assert.Equal(dueBeforeInRequest ? requestDueBefore : dueBefore, copiedInstance.DueBefore);
        Assert.Equal("1.2.3", copiedInstance.DataValues["appVersion"]);
        Assert.Equal("42", copiedInstance.DataValues["customerId"]);
        Assert.False(copiedInstance.DataValues.ContainsKey("notCopied"));
        Assert.Equal(sourceInstance.Id, copiedInstance.DataValues[DataValueKeys.CopySourceInstanceId]);
        Assert.Equal("Ola Olsen", copiedInstance.PresentationTexts["name"]);
        Assert.Equal("Ola Olsen", copiedInstance.PresentationTexts["Navn"]);
        Assert.False(copiedInstance.PresentationTexts.ContainsKey("notCopied"));

        TestData.DeleteInstanceAndData(org, app, sourceInstance.Id);
        TestData.DeleteInstanceAndData(org, app, copiedInstance.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyInstance_SimplifiedEndpoint_CopyOfCopy_SourceInstanceIdFollowsIncludedDataValues(
        bool includeSourceInstanceId
    )
    {
        var pdfMock = new Mock<IPdfGeneratorClient>(MockBehavior.Strict);
        pdfMock
            .Setup(p => p.GeneratePdf(It.IsAny<Uri>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<byte>());

        // Setup test data
        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        OverrideServicesForThisTest = services =>
        {
            services.AddSingleton(pdfMock.Object);
            services.AddSingleton(
                AppFilesMutationHook.ApplicationMetadata(app =>
                    app.CopyInstanceSettings!.IncludedDataValues = includeSourceInstanceId
                        ? [DataValueKeys.CopySourceInstanceId]
                        : []
                )
            );
        };
        HttpClient client = GetRootedClient(org, app);

        string orgToken = TestAuthentication.GetServiceOwnerToken("405003309", org: "tdd");
        string userToken = TestAuthentication.GetUserToken(1337, 501337);

        var (originalInstance, _) = await InstancesControllerFixture.CreateInstanceSimplified(
            org,
            app,
            instanceOwnerPartyId,
            client,
            orgToken
        );
        var patch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/melding", "value": {"name": "Ola Olsen"} }
            ]
            """
        );
        await UpdateInstanceData(
            org,
            app,
            client,
            userToken,
            originalInstance.Id,
            originalInstance.Data.Single().Id,
            patch
        );
        await CompleteInstance(org, app, client, userToken, originalInstance.Id);

        // original -> first copy -> second copy
        InstanceResponse firstCopy = await CopyInstanceSimplified(org, app, client, userToken, originalInstance.Id);
        Assert.Equal(originalInstance.Id, firstCopy.DataValues[DataValueKeys.CopySourceInstanceId]);
        await CompleteInstance(org, app, client, userToken, firstCopy.Id);

        InstanceResponse secondCopy = await CopyInstanceSimplified(org, app, client, userToken, firstCopy.Id);
        Assert.Equal(
            includeSourceInstanceId ? originalInstance.Id : firstCopy.Id,
            secondCopy.DataValues[DataValueKeys.CopySourceInstanceId]
        );

        TestData.DeleteInstanceAndData(org, app, originalInstance.Id);
        TestData.DeleteInstanceAndData(org, app, firstCopy.Id);
        TestData.DeleteInstanceAndData(org, app, secondCopy.Id);
    }

    [Fact]
    public async Task CopyInstance_SimplifiedEndpoint_CopiesTagsOnAttachments()
    {
        var pdfMock = new Mock<IPdfGeneratorClient>(MockBehavior.Strict);
        pdfMock
            .Setup(p => p.GeneratePdf(It.IsAny<Uri>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<byte>());

        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        OverrideServicesForThisTest = services =>
        {
            services.AddSingleton(pdfMock.Object);
            services.AddSingleton(
                AppFilesMutationHook.ApplicationMetadata(app => app.CopyInstanceSettings.IncludeAttachments = true)
            );
        };
        HttpClient client = GetRootedClient(org, app);
        string orgToken = TestAuthentication.GetServiceOwnerToken("405003309", org: "tdd");
        string userToken = TestAuthentication.GetUserToken(1337, instanceOwnerPartyId);

        // Create source instance
        var (sourceInstance, _) = await InstancesControllerFixture.CreateInstanceSimplified(
            org,
            app,
            instanceOwnerPartyId,
            client,
            userToken,
            prefill: new() { ["melding.name"] = "Ola Olsen" }
        );

        // Add a tagged attachment (customElement only allows the service owner as contributor)
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            AuthorizationSchemes.Bearer,
            orgToken
        );
        using var attachmentContent = new ByteArrayContent(Encoding.UTF8.GetBytes("attachment"));
        attachmentContent.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        attachmentContent.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
        {
            FileName = "attachment.pdf",
        };
        using var attachmentResponse = await client.PostAsync(
            $"{org}/{app}/instances/{sourceInstance.Id}/data?dataType=customElement",
            attachmentContent
        );
        Assert.Equal(HttpStatusCode.Created, attachmentResponse.StatusCode);
        var sourceAttachment = await attachmentResponse.Content.ReadFromJsonAsync<DataElement>(JsonSerializerOptions);
        Assert.NotNull(sourceAttachment);
        using var tagsResponse = await client.PutAsJsonAsync(
            $"{org}/{app}/instances/{sourceInstance.Id}/data/{sourceAttachment.Id}/tags",
            new SetTagsRequest { Tags = ["innhold"] }
        );
        Assert.Equal(HttpStatusCode.OK, tagsResponse.StatusCode);

        await CompleteInstance(org, app, client, userToken, sourceInstance.Id);

        // Copy instance
        InstanceResponse copiedInstance = await CopyInstanceSimplified(org, app, client, userToken, sourceInstance.Id);
        DataElement copiedAttachment = Assert.Single(copiedInstance.Data, d => d.DataType == "customElement");
        Assert.NotEqual(sourceAttachment.Id, copiedAttachment.Id);

        using var copiedTagsResponse = await client.GetAsync(
            $"{org}/{app}/instances/{copiedInstance.Id}/data/{copiedAttachment.Id}/tags"
        );
        Assert.Equal(HttpStatusCode.OK, copiedTagsResponse.StatusCode);
        var copiedTags = await copiedTagsResponse.Content.ReadFromJsonAsync<TagsList>(JsonSerializerOptions);
        Assert.NotNull(copiedTags);
        Assert.Equal(["innhold"], copiedTags.Tags);

        TestData.DeleteInstanceAndData(org, app, sourceInstance.Id);
        TestData.DeleteInstanceAndData(org, app, copiedInstance.Id);
    }

    [Fact]
    public async Task CopyInstance_SimplifiedEndpoint_UpdatesAttachmentIdsInFormData()
    {
        var pdfMock = new Mock<IPdfGeneratorClient>(MockBehavior.Strict);
        pdfMock
            .Setup(p => p.GeneratePdf(It.IsAny<Uri>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<byte>());

        string org = "tdd";
        string app = "contributer-restriction";
        int instanceOwnerPartyId = 501337;
        OverrideServicesForThisTest = services =>
        {
            services.AddSingleton(pdfMock.Object);
            services.AddSingleton(
                AppFilesMutationHook.ApplicationMetadata(app => app.CopyInstanceSettings.IncludeAttachments = true)
            );
        };
        HttpClient client = GetRootedClient(org, app);
        string orgToken = TestAuthentication.GetServiceOwnerToken("405003309", org: "tdd");
        string userToken = TestAuthentication.GetUserToken(1337, instanceOwnerPartyId);

        // Create source instance
        var (sourceInstance, _) = await InstancesControllerFixture.CreateInstanceSimplified(
            org,
            app,
            instanceOwnerPartyId,
            client,
            userToken,
            prefill: new() { ["melding.name"] = "Ola Olsen" }
        );

        // Add an attachment (customElement only allows the service owner as contributor)
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            AuthorizationSchemes.Bearer,
            orgToken
        );
        using var attachmentContent = new ByteArrayContent(Encoding.UTF8.GetBytes("attachment"));
        attachmentContent.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        attachmentContent.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
        {
            FileName = "attachment.pdf",
        };
        using var attachmentResponse = await client.PostAsync(
            $"{org}/{app}/instances/{sourceInstance.Id}/data?dataType=customElement",
            attachmentContent
        );
        Assert.Equal(HttpStatusCode.Created, attachmentResponse.StatusCode);
        var sourceAttachment = await attachmentResponse.Content.ReadFromJsonAsync<DataElement>(JsonSerializerOptions);
        Assert.NotNull(sourceAttachment);

        // Reference the attachment from a list row, like a FileUpload in a repeating group
        string formDataGuid = sourceInstance.Data.Single(d => d.DataType == "default").Id;
        var patch = JsonPatchOperation.ParseList(
            $$"""
            [
                { "op": "add", "path": "/melding/nested_list", "value": [{"key": "{{sourceAttachment.Id}}"}] }
            ]
            """
        );
        await UpdateInstanceData(org, app, client, userToken, sourceInstance.Id, formDataGuid, patch);

        await CompleteInstance(org, app, client, userToken, sourceInstance.Id);

        // Copy instance
        InstanceResponse copiedInstance = await CopyInstanceSimplified(org, app, client, userToken, sourceInstance.Id);
        DataElement copiedAttachment = Assert.Single(copiedInstance.Data, d => d.DataType == "customElement");
        DataElement copiedFormData = Assert.Single(copiedInstance.Data, d => d.DataType == "default");

        using var copiedFormDataResponse = await client.GetAsync(
            $"{org}/{app}/instances/{copiedInstance.Id}/data/{copiedFormData.Id}"
        );
        Assert.Equal(HttpStatusCode.OK, copiedFormDataResponse.StatusCode);
        var copiedSkjema = await copiedFormDataResponse.Content.ReadFromJsonAsync<Skjema>(JsonSerializerOptions);
        Assert.NotNull(copiedSkjema?.Melding?.NestedList);
        Nested copiedRow = Assert.Single(copiedSkjema.Melding.NestedList);
        Assert.Equal(copiedAttachment.Id, copiedRow.Key);

        TestData.DeleteInstanceAndData(org, app, sourceInstance.Id);
        TestData.DeleteInstanceAndData(org, app, copiedInstance.Id);
    }

    private async Task<InstanceResponse> CopyInstanceSimplified(
        string org,
        string app,
        HttpClient client,
        string token,
        string sourceInstanceId
    )
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
        var body = $$"""
                {
                    "prefill": {},
                    "instanceOwner": {
                        "partyId": "{{sourceInstanceId.Split("/")[0]}}"
                    },
                    "sourceInstanceId": "{{sourceInstanceId}}"
                }
            """;
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync($"{org}/{app}/instances/create", content);
        var responseContent = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(responseContent);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var copiedInstance = JsonSerializer.Deserialize<InstanceResponse>(responseContent, JsonSerializerOptions);
        Assert.NotNull(copiedInstance);
        return copiedInstance;
    }

    private async Task UpdateInstanceData(
        string org,
        string app,
        HttpClient client,
        string token,
        string instanceId,
        string dataGuid,
        List<JsonPatchOperation> patch
    )
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        var serializedPatch = JsonSerializer.Serialize(
            new DataPatchRequest() { Patch = patch, IgnoredValidators = [] },
            JsonSerializerOptions
        );
        OutputHelper.WriteLine(serializedPatch);
        using var updateDataElementContent = new StringContent(serializedPatch, Encoding.UTF8, "application/json");
        using var response = await client.PatchAsync(
            $"/{org}/{app}/instances/{instanceId}/data/{dataGuid}",
            updateDataElementContent
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task CompleteInstance(string org, string app, HttpClient client, string token, string instanceId)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        using var nextResponse = await client.PutAsync($"{org}/{app}/instances/{instanceId}/process/next", null);
        var nextResponseContent = await nextResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(nextResponseContent);
        Assert.Equal(HttpStatusCode.OK, nextResponse.StatusCode);
    }

    private void RouteStorageRequestsToFileBackedInterceptor(
        string org,
        string app,
        StorageClientInterceptor storage,
        HttpMessageInvoker storageInvoker
    )
    {
        var seededInstances = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        SendAsync = async message =>
        {
            if (TryParseStorageMutationRequest(message.RequestUri, out int partyId, out Guid instanceGuid))
            {
                await EnsureStorageInterceptorHasInstance(org, app, storage, seededInstances, partyId, instanceGuid);
                var response = await storageInvoker.SendAsync(message, CancellationToken.None);
                if (response.IsSuccessStatusCode)
                {
                    await PersistStorageInterceptorData(org, app, storage, partyId, instanceGuid);
                }

                return response;
            }

            if (
                message.Method == HttpMethod.Get
                && TryParseStorageDataRequest(message.RequestUri, out partyId, out instanceGuid)
            )
            {
                await EnsureStorageInterceptorHasInstance(org, app, storage, seededInstances, partyId, instanceGuid);
                return await storageInvoker.SendAsync(message, CancellationToken.None);
            }

            throw new NotImplementedException(
                $"Unexpected real HTTP request in test: {message.Method} {message.RequestUri}"
            );
        };
    }

    private static void ReplaceProcessEngineForStorePartsTest(IServiceCollection services)
    {
        services.RemoveAll<IProcessEngine>();
        services.AddSingleton<IProcessEngine, StorePartsTestProcessEngine>();
    }

    private static void UseHttpDataClient(IServiceCollection services)
    {
        services.RemoveAll<IDataClient>();
        services.AddHttpClient<IDataClient, DataClient>();
    }

    private static StorageClientInterceptor CreateStorageInterceptor(string org, string app)
    {
        var metadataJson = File.ReadAllText(TestData.GetApplicationMetadataPath(org, app));
        var applicationMetadata = JsonSerializer.Deserialize<ApplicationMetadata>(metadataJson, JsonSerializerOptions)!;
        foreach (var dataType in applicationMetadata.DataTypes.Where(dataType => dataType.AllowedContentTypes is null))
        {
            dataType.AllowedContentTypes = ["application/octet-stream", "application/pdf", "image/png"];
        }

        return new StorageClientInterceptor(applicationMetadata);
    }

    private static bool TryParseStorageMutationRequest(Uri? uri, out int instanceOwnerPartyId, out Guid instanceGuid)
    {
        string[]? path = uri?.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (
            path is ["storage", "api", "v1", "instances", var partyId, var guid, "mutations"]
            && int.TryParse(partyId, out instanceOwnerPartyId)
            && Guid.TryParse(guid, out instanceGuid)
        )
        {
            return true;
        }

        instanceOwnerPartyId = 0;
        instanceGuid = Guid.Empty;
        return false;
    }

    private static bool TryParseStorageDataRequest(Uri? uri, out int instanceOwnerPartyId, out Guid instanceGuid)
    {
        string[]? path = uri?.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (
            path is ["storage", "api", "v1", "instances", var partyId, var guid, "data", _]
            && int.TryParse(partyId, out instanceOwnerPartyId)
            && Guid.TryParse(guid, out instanceGuid)
        )
        {
            return true;
        }

        instanceOwnerPartyId = 0;
        instanceGuid = Guid.Empty;
        return false;
    }

    private static async Task EnsureStorageInterceptorHasInstance(
        string org,
        string app,
        StorageClientInterceptor storage,
        HashSet<string> seededInstances,
        int instanceOwnerPartyId,
        Guid instanceGuid
    )
    {
        string instanceId = $"{instanceOwnerPartyId}/{instanceGuid}";
        if (!seededInstances.Add(instanceId))
        {
            return;
        }

        var instance = await TestData.GetInstance(org, app, instanceOwnerPartyId, instanceGuid);
        instance.Data = ReadDataElementsFromTestFiles(org, app, instanceOwnerPartyId, instanceGuid);
        storage.AddInstance(instance);

        foreach (var dataElement in instance.Data)
        {
            var dataElementGuid = Guid.Parse(dataElement.Id);
            var blobPath = TestData.GetDataBlobPath(org, app, instanceOwnerPartyId, instanceGuid, dataElementGuid);
            if (File.Exists(blobPath))
            {
                storage.AddDataRaw(
                    dataElementGuid,
                    await File.ReadAllBytesAsync(blobPath),
                    StorageClientInterceptor.CreateBlobVersionId(1)
                );
            }
        }
    }

    private static List<DataElement> ReadDataElementsFromTestFiles(
        string org,
        string app,
        int instanceOwnerPartyId,
        Guid instanceGuid
    )
    {
        string dataDirectory = TestData.GetDataDirectory(org, app, instanceOwnerPartyId, instanceGuid);
        if (!Directory.Exists(dataDirectory))
        {
            return [];
        }

        return Directory
            .GetFiles(dataDirectory, "*.json")
            .Where(file => !file.Contains(".pretest", StringComparison.Ordinal))
            .Select(file => JsonSerializer.Deserialize<DataElement>(File.ReadAllText(file), JsonSerializerOptions)!)
            .ToList();
    }

    private static async Task PersistStorageInterceptorData(
        string org,
        string app,
        StorageClientInterceptor storage,
        int instanceOwnerPartyId,
        Guid instanceGuid
    )
    {
        var (instance, data) = storage.GetInstanceAndData(instanceOwnerPartyId, instanceGuid);
        string instancePath = TestData.GetInstancePath(org, app, instanceOwnerPartyId, instanceGuid);
        await InstanceClientMockSi.WriteJsonFile(instancePath, instance);

        foreach (var dataElement in instance.Data)
        {
            string dataElementPath = TestData.GetDataElementPath(
                org,
                app,
                instanceOwnerPartyId,
                instanceGuid,
                Guid.Parse(dataElement.Id)
            );
            Directory.CreateDirectory(Path.GetDirectoryName(dataElementPath)!);
            await InstanceClientMockSi.WriteJsonFile(dataElementPath, dataElement);

            string blobPath = TestData.GetDataBlobPath(
                org,
                app,
                instanceOwnerPartyId,
                instanceGuid,
                Guid.Parse(dataElement.Id)
            );
            Directory.CreateDirectory(Path.GetDirectoryName(blobPath)!);
            await File.WriteAllBytesAsync(blobPath, data[dataElement.Id]);
        }
    }

    private sealed class StorePartsTestProcessEngine : IProcessEngine
    {
        public Task<ProcessChangeResult> CreateInitialProcessState(ProcessStartRequest request)
        {
            ProcessState? oldProcessState = request.Instance.Process;
            request.Instance.Process = new ProcessState
            {
                CurrentTask = new ProcessElementInfo { ElementId = "Task_1" },
            };

            return Task.FromResult(
                new ProcessChangeResult
                {
                    Success = true,
                    ProcessStateChange = new ProcessStateChange
                    {
                        OldProcessState = oldProcessState,
                        NewProcessState = request.Instance.Process,
                        Events = [],
                    },
                }
            );
        }

        public Task<Instance> SubmitInitialProcessState(
            Instance instance,
            StorageVersionMetadata versions,
            ProcessStateChange processStateChange,
            bool isInstantiation = false,
            Dictionary<string, string>? prefill = null,
            InstantiationNotification? notification = null,
            string? language = null,
            CancellationToken cancellationToken = default
        ) => Task.FromResult(instance);

        public Task<ProcessChangeResult> Next(
            ProcessNextRequest request,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ProcessChangeResult> ResumeCurrentTask(
            ProcessNextRequest request,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task EnqueueProcessNext(
            IInstanceDataAccessor dataAccessor,
            Actor actor,
            Guid dependsOnWorkflowId,
            string collectionKey,
            string state,
            DateTimeOffset executionReferenceTime,
            string? action,
            string idempotencyKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();
    }

    private sealed class RejectingWorkflowEngineClient(HttpStatusCode statusCode) : IWorkflowEngineClient
    {
        public Task<WorkflowEnqueueResponse.Accepted> EnqueueWorkflows(
            string ns,
            string idempotencyKey,
            string? collectionKey,
            WorkflowEnqueueRequest request,
            CancellationToken cancellationToken = default
        ) => throw new HttpRequestException("Workflow engine rejected enqueue.", null, statusCode);

        public Task<WorkflowStatusResponse?> GetWorkflow(
            string ns,
            Guid workflowId,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<WorkflowCollectionDetailResponse?> GetCollection(
            string ns,
            string key,
            CancellationToken cancellationToken = default
        ) => Task.FromResult<WorkflowCollectionDetailResponse?>(null);

        public IAsyncEnumerable<WorkflowCollectionDetailResponse> StreamCollectionEvents(
            string ns,
            string key,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<WorkflowStatusResponse>> ListWorkflows(
            string ns,
            string? collectionKey = null,
            Dictionary<string, string>? labels = null,
            IReadOnlyList<PersistentItemStatus>? statuses = null,
            CancellationToken cancellationToken = default
        ) => Task.FromResult<IReadOnlyList<WorkflowStatusResponse>>([]);

        public Task<CancelWorkflowResponse> CancelWorkflow(
            string ns,
            Guid workflowId,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<AbandonWorkflowResponse> AbandonWorkflow(
            string ns,
            Guid workflowId,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ResumeWorkflowResponse> ResumeWorkflow(
            string ns,
            Guid workflowId,
            bool cascade = false,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<MailboxMintResult> MintMailbox(
            string ns,
            MailboxCreateRequest request,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<MailboxResponse?> CloseMailbox(
            string ns,
            Guid mailboxId,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<MailboxDeliveryResult> DeliverToMailbox(
            string ns,
            Guid mailboxId,
            MailboxDeliveryRequest request,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();
    }

    private sealed class AcceptedFailingWorkflowEngineClient : IWorkflowEngineClient
    {
        private readonly Guid _workflowId = Guid.NewGuid();
        private string? _collectionKey;

        public bool WorkflowReadFails { get; init; }

        public bool Abandoned { get; private set; }

        public Task<WorkflowEnqueueResponse.Accepted> EnqueueWorkflows(
            string ns,
            string idempotencyKey,
            string? collectionKey,
            WorkflowEnqueueRequest request,
            CancellationToken cancellationToken = default
        )
        {
            _collectionKey = collectionKey;
            return Task.FromResult(
                new WorkflowEnqueueResponse.Accepted
                {
                    Workflows = [new WorkflowResult { DatabaseId = _workflowId, Namespace = ns }],
                }
            );
        }

        public Task<WorkflowStatusResponse?> GetWorkflow(
            string ns,
            Guid workflowId,
            CancellationToken cancellationToken = default
        ) =>
            WorkflowReadFails
                ? throw new HttpRequestException("Simulated engine outage.")
                : Task.FromResult<WorkflowStatusResponse?>(CreateFailedWorkflow(ns, _collectionKey));

        public Task<WorkflowCollectionDetailResponse?> GetCollection(
            string ns,
            string key,
            CancellationToken cancellationToken = default
        ) =>
            Task.FromResult<WorkflowCollectionDetailResponse?>(
                new WorkflowCollectionDetailResponse
                {
                    Key = key,
                    Namespace = ns,
                    Heads =
                    [
                        new CollectionHeadStatus
                        {
                            DatabaseId = _workflowId,
                            Status = PersistentItemStatus.Failed,
                            StepsCompleted = 0,
                            StepsTotal = 1,
                        },
                    ],
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow,
                }
            );

        public async IAsyncEnumerable<WorkflowCollectionDetailResponse> StreamCollectionEvents(
            string ns,
            string key,
            [EnumeratorCancellation] CancellationToken cancellationToken = default
        )
        {
            yield return (await GetCollection(ns, key, cancellationToken))!;
        }

        public Task<IReadOnlyList<WorkflowStatusResponse>> ListWorkflows(
            string ns,
            string? collectionKey = null,
            Dictionary<string, string>? labels = null,
            IReadOnlyList<PersistentItemStatus>? statuses = null,
            CancellationToken cancellationToken = default
        ) =>
            Task.FromResult<IReadOnlyList<WorkflowStatusResponse>>([
                CreateFailedWorkflow(ns, collectionKey ?? _collectionKey),
            ]);

        private WorkflowStatusResponse CreateFailedWorkflow(string ns, string? collectionKey) =>
            new()
            {
                DatabaseId = _workflowId,
                OperationId = "Process next: StartEvent_1 -> Task_1",
                IdempotencyKey = "accepted-failing-workflow",
                Namespace = ns,
                CollectionKey = collectionKey,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
                OverallStatus = PersistentItemStatus.Failed,
                Role = WorkflowRole.Primary,
                Steps =
                [
                    new StepStatusResponse
                    {
                        DatabaseId = Guid.NewGuid(),
                        OperationId = "StartTask",
                        ProcessingOrder = 0,
                        Command = new StepStatusResponse.CommandDetails { Type = "app" },
                        Status = PersistentItemStatus.Failed,
                        RetryCount = 0,
                        ErrorHistory =
                        [
                            new ErrorEntry(
                                DateTimeOffset.UtcNow,
                                "Simulated workflow callback failure.",
                                StatusCodes.Status500InternalServerError,
                                WasRetryable: true
                            ),
                        ],
                    },
                ],
            };

        public Task<CancelWorkflowResponse> CancelWorkflow(
            string ns,
            Guid workflowId,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<AbandonWorkflowResponse> AbandonWorkflow(
            string ns,
            Guid workflowId,
            CancellationToken cancellationToken = default
        )
        {
            Abandoned = true;
            return Task.FromResult(new AbandonWorkflowResponse(workflowId, DateTimeOffset.UtcNow));
        }

        public Task<ResumeWorkflowResponse> ResumeWorkflow(
            string ns,
            Guid workflowId,
            bool cascade = false,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<MailboxMintResult> MintMailbox(
            string ns,
            MailboxCreateRequest request,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<MailboxResponse?> CloseMailbox(
            string ns,
            Guid mailboxId,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<MailboxDeliveryResult> DeliverToMailbox(
            string ns,
            Guid mailboxId,
            MailboxDeliveryRequest request,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();
    }

    /// <summary>
    /// Storage where something else changes the process of an instance as soon as the instance is created.
    /// </summary>
    private sealed class AdvancingInstanceClient(
        IInstanceClientWithStorageMetadata inner,
        Action<StorageVersionMetadata> onCreated,
        Action<ProcessState>? change = null
    ) : IInstanceClientWithStorageMetadata
    {
        public async Task<InstanceWithStorageMetadata> CreateInstanceWithStorageMetadata(
            string org,
            string app,
            Instance instanceTemplate,
            StorageAuthenticationMethod? authenticationMethod = null,
            CancellationToken cancellationToken = default
        )
        {
            InstanceWithStorageMetadata created = await inner.CreateInstanceWithStorageMetadata(
                org,
                app,
                instanceTemplate,
                authenticationMethod,
                cancellationToken
            );
            onCreated(created.Metadata);

            InstanceWithStorageMetadata other = await inner.GetInstanceWithStorageMetadata(
                created.Instance,
                cancellationToken: cancellationToken
            );
            if (change is not null)
            {
                change(other.Instance.Process);
            }
            else
            {
                other.Instance.Process.CurrentTask = new ProcessElementInfo
                {
                    ElementId = "Task_Other",
                    Flow = 3,
                    AltinnTaskType = "data",
                };
            }

            await inner.UpdateProcessAndEventsWithStorageMetadata(
                other.Instance,
                [],
                cancellationToken: cancellationToken
            );
            return created;
        }

        public Task<InstanceWithStorageMetadata> GetInstanceWithStorageMetadata(
            Instance instance,
            StorageAuthenticationMethod? authenticationMethod = null,
            CancellationToken cancellationToken = default
        ) => inner.GetInstanceWithStorageMetadata(instance, authenticationMethod, cancellationToken);

        public Task<InstanceWithStorageMetadata> GetInstanceWithStorageMetadata(
            string app,
            string org,
            int instanceOwnerPartyId,
            Guid instanceId,
            StorageAuthenticationMethod? authenticationMethod = null,
            CancellationToken cancellationToken = default
        ) =>
            inner.GetInstanceWithStorageMetadata(
                app,
                org,
                instanceOwnerPartyId,
                instanceId,
                authenticationMethod,
                cancellationToken
            );

        public Task<InstanceWithStorageMetadata> UpdatePresentationTextsWithStorageMetadata(
            int instanceOwnerPartyId,
            Guid instanceGuid,
            PresentationTexts presentationTexts,
            StorageAuthenticationMethod? authenticationMethod = null,
            StorageWritePreconditions? preconditions = null,
            CancellationToken cancellationToken = default
        ) =>
            inner.UpdatePresentationTextsWithStorageMetadata(
                instanceOwnerPartyId,
                instanceGuid,
                presentationTexts,
                authenticationMethod,
                preconditions,
                cancellationToken
            );

        public Task<InstanceWithStorageMetadata> UpdateDataValuesWithStorageMetadata(
            int instanceOwnerPartyId,
            Guid instanceGuid,
            DataValues dataValues,
            StorageAuthenticationMethod? authenticationMethod = null,
            StorageWritePreconditions? preconditions = null,
            CancellationToken cancellationToken = default
        ) =>
            inner.UpdateDataValuesWithStorageMetadata(
                instanceOwnerPartyId,
                instanceGuid,
                dataValues,
                authenticationMethod,
                preconditions,
                cancellationToken
            );

        public Task<InstanceWithStorageMetadata> UpdateProcessAndEventsWithStorageMetadata(
            Instance instance,
            List<InstanceEvent> events,
            StorageAuthenticationMethod? authenticationMethod = null,
            StorageWritePreconditions? preconditions = null,
            CancellationToken cancellationToken = default
        ) =>
            inner.UpdateProcessAndEventsWithStorageMetadata(
                instance,
                events,
                authenticationMethod,
                preconditions,
                cancellationToken
            );
    }

    /// <summary>
    /// Storage that takes every write but a delete of the instance, which it refuses.
    /// </summary>
    private sealed class DeleteRefusingMutationClient(IInstanceMutationClient inner) : IInstanceMutationClient
    {
        public Task<InstanceMutationWithStorageMetadata> CommitInstanceMutationWithStorageMetadata(
            int instanceOwnerPartyId,
            Guid instanceGuid,
            StorageInstanceMutationRequest mutation,
            IReadOnlyDictionary<string, StorageInstanceMutationContent> contentParts,
            StorageAuthenticationMethod? authenticationMethod = null,
            StorageWritePreconditions? preconditions = null,
            CancellationToken cancellationToken = default
        ) =>
            mutation.DeleteInstance is not null
                ? throw new PlatformHttpException(HttpStatusCode.Forbidden, "forbidden")
                : inner.CommitInstanceMutationWithStorageMetadata(
                    instanceOwnerPartyId,
                    instanceGuid,
                    mutation,
                    contentParts,
                    authenticationMethod,
                    preconditions,
                    cancellationToken
                );

        public Task<InstanceMutationWithStorageMetadata?> LookUpCommittedInstanceMutation(
            int instanceOwnerPartyId,
            Guid instanceGuid,
            StorageAuthenticationMethod authenticationMethod,
            StorageWritePreconditions preconditions,
            CancellationToken cancellationToken = default
        ) =>
            inner.LookUpCommittedInstanceMutation(
                instanceOwnerPartyId,
                instanceGuid,
                authenticationMethod,
                preconditions,
                cancellationToken
            );
    }
}

public class FilenameAnalyzerStub : IFileAnalyzer
{
    public string Id { get; private set; } = "mimeTypeAnalyser";

    public Task<FileAnalysisResult> Analyze(Stream stream, string? filename = null)
    {
        return Task.FromResult(
            new FileAnalysisResult(Id)
            {
                MimeType = "image/png",
                Filename = filename,
                Extensions = new List<string>() { "png" },
            }
        );
    }
}

public class FilenameValidatorStub : IFileValidator
{
    public string Id { get; private set; } = "mimeTypeValidator";

    public Task<(bool Success, IEnumerable<ValidationIssue> Errors)> Validate(
        DataType dataType,
        IEnumerable<FileAnalysisResult> fileAnalysisResults
    )
    {
        List<ValidationIssue> errors = new();

        var fileAnalysisResult = fileAnalysisResults.FirstOrDefault();
        var filename = fileAnalysisResult?.Filename;

        if (string.IsNullOrEmpty(filename))
        {
            return Task.FromResult((true, (IEnumerable<ValidationIssue>)errors));
        }

        // Check for disallowed file extensions (simulating filename validation)
        string[] disallowedExtensions = [".exe", ".bat", ".sh", ".cmd", ".ps1"];
        string extension = Path.GetExtension(filename).ToLowerInvariant();

        if (disallowedExtensions.Contains(extension))
        {
            ValidationIssue error = new()
            {
                Source = ValidationIssueSources.File,
                Code = ValidationIssueCodes.DataElementCodes.InvalidFileNameFormat,
                Severity = ValidationIssueSeverity.Error,
                Description = $"Invalid filename: '{filename}' has a disallowed extension '{extension}'.",
            };

            errors.Add(error);
            return Task.FromResult((false, (IEnumerable<ValidationIssue>)errors));
        }

        return Task.FromResult((true, (IEnumerable<ValidationIssue>)errors));
    }
}
