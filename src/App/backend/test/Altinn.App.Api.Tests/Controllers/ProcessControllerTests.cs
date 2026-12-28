using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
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
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.App.Core.Models.Process;
using Altinn.App.Core.Models.UserAction;
using Altinn.App.Core.Models.Validation;
using Altinn.App.Tests.Common.Auth;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using App.IntegrationTests.Mocks.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Newtonsoft.Json;
using Xunit.Abstractions;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace Altinn.App.Api.Tests.Controllers;

public class ProcessControllerTests : ApiTestBase
{
    // Define constants
    private const string Org = "tdd";
    private const string App = "contributer-restriction";
    private const int InstanceOwnerPartyId = 500600;
    private static readonly Guid _instanceGuid = new("5a2fa5ec-f97c-4816-b57a-dc78a981917e");
    private static readonly string _instanceId = $"{InstanceOwnerPartyId}/{_instanceGuid}";
    private static readonly Guid _dataGuid = new("cd691c32-ae36-4555-8aee-0b7054a413e4");
    private static readonly JsonSerializerOptions _jsonSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        UnknownTypeHandling = JsonUnknownTypeHandling.JsonElement,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // Define mocks
    private readonly Mock<IDataProcessor> _dataProcessorMock = new(MockBehavior.Strict);
    private readonly Mock<IFormDataValidator> _formDataValidatorMock = new(MockBehavior.Strict);

    // Constructor with common setup
    public ProcessControllerTests(ITestOutputHelper outputHelper)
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

    [Theory]
    [InlineData("Per Olsen", "nb", "EndEvent_1", true)]
    [InlineData("Per Olsen", "nb", "EndEvent_1", false)]
    [InlineData("Per Olsen", "en", "EndEvent_1", true)]
    [InlineData("Per Olsen", "nn", "EndEvent_1", true)]
    [InlineData("A different name", "en", "EndEvent_Other", true)]
    [InlineData("A different name", "en", "EndEvent_Other", false)]
    public async Task NextElement_ExpressionGateway_TakesTheBranchTheDataSelects(
        string expectedName,
        string language,
        string expectedEnd,
        bool cacheFormData
    )
    {
        string bpmn = await File.ReadAllTextAsync(
            Path.Join(TestData.GetApplicationDirectory(Org, App), "config/process/process.bpmn")
        );
        bpmn = bpmn.Replace(
            "sourceRef=\"Task_1\" targetRef=\"EndEvent_1\"",
            "sourceRef=\"Task_1\" targetRef=\"Gateway_1\"",
            StringComparison.Ordinal
        );
        bpmn = bpmn.Replace(
            "</bpmn:process>",
            $$"""
            <bpmn:exclusiveGateway id="Gateway_1">
              <bpmn:incoming>SequenceFlow_1oot28q</bpmn:incoming>
              <bpmn:outgoing>Flow_match</bpmn:outgoing>
              <bpmn:outgoing>Flow_other</bpmn:outgoing>
              <bpmn:extensionElements><altinn:gatewayExtension><altinn:connectedDataTypeId>default</altinn:connectedDataTypeId></altinn:gatewayExtension></bpmn:extensionElements>
            </bpmn:exclusiveGateway>
            <bpmn:endEvent id="EndEvent_Other"><bpmn:incoming>Flow_other</bpmn:incoming></bpmn:endEvent>
            <bpmn:sequenceFlow id="Flow_match" sourceRef="Gateway_1" targetRef="EndEvent_1">
              <bpmn:conditionExpression>["and", ["equals", ["dataModel", "melding.name"], "{{expectedName}}"], ["equals", ["language"], "{{language}}"]]</bpmn:conditionExpression>
            </bpmn:sequenceFlow>
            <bpmn:sequenceFlow id="Flow_other" sourceRef="Gateway_1" targetRef="EndEvent_Other">
              <bpmn:conditionExpression>["or", ["notEquals", ["dataModel", "melding.name"], "{{expectedName}}"], ["notEquals", ["language"], "{{language}}"]]</bpmn:conditionExpression>
            </bpmn:sequenceFlow>
            </bpmn:process>
            """,
            StringComparison.Ordinal
        );
        var processClient = new Mock<IProcessClient>(MockBehavior.Strict);
        processClient
            .Setup(p => p.GetProcessDefinition())
            .Returns(() => new MemoryStream(Encoding.UTF8.GetBytes(bpmn)));
        bool callbackStarted = false;
        bool authenticationReadAfterCallbackStarted = false;
        bool formReadAfterCallbackStarted = false;
        int formReads = 0;
        var callbackVersionReads = new List<(string? BlobVersionId, StorageAuthenticationMethod? Auth)>();
        var requestReadVersions = new HashSet<string?>();
        using var client = GetRootedUserClient(
            Org,
            App,
            1337,
            InstanceOwnerPartyId,
            configureServices: services =>
            {
                var authentication = TestAuthentication.GetUserAuthentication(
                    userPartyId: InstanceOwnerPartyId,
                    profileSettingPreference: new() { Language = language }
                );
                var authenticationContext = new Mock<IAuthenticationContext>(MockBehavior.Strict);
                authenticationContext
                    .SetupGet(a => a.Current)
                    .Returns(() =>
                    {
                        authenticationReadAfterCallbackStarted |= callbackStarted;
                        return authentication;
                    });
                services.AddSingleton(authenticationContext.Object);
                services.AddSingleton(processClient.Object);
                services.AddSingleton(SetupPdfGeneratorMock().Object);
                services.Configure<AppSettings>(settings => settings.CacheFormDataInWorkflowState = cacheFormData);
                services.AddTransient<IInstanceMutationClient>(sp => new CallbackPrincipalAcquireMutationClient(
                    (IInstanceMutationClient)sp.GetRequiredService<IDataClient>(),
                    () =>
                    {
                        callbackStarted = true;
                        sp.GetRequiredService<IHttpContextAccessor>().HttpContext!.User = new ClaimsPrincipal(
                            new ClaimsIdentity(authenticationType: WorkflowCallbackAuthentication.Scheme)
                        );
                    }
                ));
                services.AddTransient<IDataClientWithStorageMetadata>(sp =>
                {
                    var underlying = (IDataClientWithStorageMetadata)sp.GetRequiredService<IDataClient>();
                    var guard = new Mock<IDataClientWithStorageMetadata>(MockBehavior.Strict);
                    guard
                        .Setup(d =>
                            d.GetDataBytesWithExpectedBlobVersionId(
                                It.IsAny<int>(),
                                It.IsAny<Guid>(),
                                It.IsAny<Guid>(),
                                It.IsAny<StorageAuthenticationMethod?>(),
                                It.IsAny<string?>(),
                                It.IsAny<CancellationToken>()
                            )
                        )
                        .Returns(
                            (
                                int partyId,
                                Guid instanceId,
                                Guid dataId,
                                StorageAuthenticationMethod? auth,
                                string? version,
                                CancellationToken cancellationToken
                            ) =>
                            {
                                formReadAfterCallbackStarted |= callbackStarted;
                                formReads++;
                                if (callbackStarted)
                                {
                                    callbackVersionReads.Add((version, auth));
                                }
                                else
                                {
                                    requestReadVersions.Add(version);
                                }
                                return underlying.GetDataBytesWithExpectedBlobVersionId(
                                    partyId,
                                    instanceId,
                                    dataId,
                                    auth,
                                    version,
                                    cancellationToken
                                );
                            }
                        );
                    return guard.Object;
                });
            }
        );
        using var response = await client.PutAsync($"{Org}/{App}/instances/{_instanceId}/process/next", null);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.True(callbackStarted);
        Assert.False(
            authenticationReadAfterCallbackStarted,
            "The continuation must build the transition from the captured actor, not the callback request's authentication context."
        );
        if (cacheFormData)
        {
            Assert.False(
                formReadAfterCallbackStarted,
                "Callback form data must come from the restored unit of work, with no Storage read under the callback principal."
            );
        }
        else
        {
            Assert.NotEmpty(callbackVersionReads);
            string capturedBlobVersionId = Assert.Single(requestReadVersions)!;
            Assert.All(
                callbackVersionReads,
                read =>
                {
                    Assert.Equal(capturedBlobVersionId, read.BlobVersionId);
                    Assert.Equal(StorageAuthenticationMethod.ServiceOwner(), read.Auth);
                }
            );
        }
        Assert.True(formReads > 0);
        var instance = await TestData.GetInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
        Assert.Equal(expectedEnd, instance.Process.EndEvent);
        var workflows = await Services
            .GetRequiredService<IWorkflowEngineClient>()
            .ListWorkflows(
                Services.GetRequiredService<Altinn.App.Core.Models.AppIdentifier>().ToString(),
                _instanceGuid.ToString()
            );
        var acquireWorkflow = Assert.Single(
            workflows,
            w => w.Steps.Count == 1 && w.Steps[0].OperationId == ProcessingStatusAcquirer.Key
        );
        var continuation = Assert.Single(workflows, w => w.Steps.Any(s => s.OperationId == CommitProcessState.Key));
        Assert.NotNull(acquireWorkflow.Labels);
        Assert.False(acquireWorkflow.Labels.ContainsKey(ProcessNextRequestFactory.ProcessNextTargetTaskLabel));
        Assert.Equal(PersistentItemStatus.Completed, acquireWorkflow.OverallStatus);
        Assert.Equal(PersistentItemStatus.Completed, continuation.OverallStatus);
        Assert.Equal(acquireWorkflow.Steps.Single().DatabaseId.ToString(), continuation.IdempotencyKey);
    }

    [Fact]
    public async Task NextElement_WhenCurrentTaskWasRemovedFromBpmn_ReturnsErrorWithoutEnqueueOrAcquisition()
    {
        string bpmn = await File.ReadAllTextAsync(
            Path.Join(TestData.GetApplicationDirectory(Org, App), "config/process/process.bpmn")
        );
        // An existing instance still names Task_1 after an app upgrade renamed the task in its definition.
        bpmn = bpmn.Replace("Task_1", "RenamedTask", StringComparison.Ordinal);
        var processClient = new Mock<IProcessClient>(MockBehavior.Strict);
        processClient
            .Setup(p => p.GetProcessDefinition())
            .Returns(() => new MemoryStream(Encoding.UTF8.GetBytes(bpmn)));
        var workflowEngineService = new Mock<IWorkflowEngineService>(MockBehavior.Strict);
        await TestData.SetProcessStatus(Org, App, InstanceOwnerPartyId, _instanceGuid, ProcessStatus.Idle);
        var before = await TestData.GetInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
        using var client = GetRootedUserClient(
            Org,
            App,
            1337,
            InstanceOwnerPartyId,
            configureServices: services =>
            {
                services.AddSingleton(processClient.Object);
                services.AddSingleton(workflowEngineService.Object);
            }
        );

        using var response = await client.PutAsync($"{Org}/{App}/instances/{_instanceId}/process/next", null);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(
            "Could not prepare the next process transition.",
            problem.RootElement.GetProperty("detail").GetString()
        );
        var after = await TestData.GetInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
        Assert.Equal(JsonSerializer.Serialize(before.Process), JsonSerializer.Serialize(after.Process));
        Assert.Equal(ProcessStatus.Idle, after.Process.Status);
        workflowEngineService.VerifyNoOtherCalls();
    }

    /// <summary>
    /// Marks the start of the acquire callback at its compare-and-set, the only mutation that expects an idle
    /// status, and switches the request principal to the callback's from there on.
    /// </summary>
    private sealed class CallbackPrincipalAcquireMutationClient(IInstanceMutationClient inner, Action enterCallback)
        : IInstanceMutationClient
    {
        public Task<InstanceMutationWithStorageMetadata> CommitInstanceMutationWithStorageMetadata(
            int instanceOwnerPartyId,
            Guid instanceGuid,
            StorageInstanceMutationRequest mutation,
            IReadOnlyDictionary<string, StorageInstanceMutationContent> contentParts,
            StorageAuthenticationMethod? authenticationMethod = null,
            StorageWritePreconditions? preconditions = null,
            CancellationToken cancellationToken = default
        )
        {
            if (mutation.ExpectedProcessStatus == ProcessStatus.Idle)
            {
                enterCallback();
            }

            return inner.CommitInstanceMutationWithStorageMetadata(
                instanceOwnerPartyId,
                instanceGuid,
                mutation,
                contentParts,
                authenticationMethod,
                preconditions,
                cancellationToken
            );
        }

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

    [Fact]
    public async Task Get_ShouldReturnProcessTasks()
    {
        string org = "tdd";
        string app = "contributer-restriction";
        int partyId = 500000;
        Guid instanceId = new Guid("5d9e906b-83ed-44df-85a7-2f104c640bff");

        HttpClient client = GetRootedUserClient(org, app, 1337, partyId, 3);

        TestData.PrepareInstance(org, app, partyId, instanceId);

        string url = $"/{org}/{app}/instances/{partyId}/{instanceId}/process";
        HttpResponseMessage response = await client.GetAsync(url);
        TestData.DeleteInstanceAndData(org, app, partyId, instanceId);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var content = await response.Content.ReadAsStringAsync();
        var expectedString = """
            {
              "currentTask": {
                "actions": {
                  "read": true,
                  "write": true
                },
                "userActions": [
                  {
                    "id": "read",
                    "authorized": true,
                    "type": "ProcessAction"
                  },
                  {
                    "id": "write",
                    "authorized": true,
                    "type": "ProcessAction"
                  }
                ],
                "read": true,
                "write": true,
                "flow": 2,
                "started": "2019-12-05T13:24:34.9196661Z",
                "elementId": "Task_1",
                "name": "Utfylling",
                "altinnTaskType": "data",
                "ended": null,
                "validated": {
                  "timestamp": "2020-02-07T10:46:36.985894Z",
                  "canCompleteTask": false
                },
                "flowType": null
              },
              "processTasks": [
                {
                  "altinnTaskType": "data",
                  "elementId": "Task_1"
                }
              ],
              "status": "processing",
              "started": "2019-12-05T13:24:34.8412179Z",
              "startEvent": "StartEvent_1",
              "ended": null,
              "endEvent": null
            }
            """;
        CompareResult<AppProcessState>(expectedString, content);
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData(null, "nn")]
    public async Task RunProcessNext_TaskEndGetsTheLanguageTheUserChose_OrTheirProfileLanguage(
        string? language,
        string expected
    )
    {
        var taskEnd = new LanguageCapturingTaskEndHandler();
        OverrideServicesForThisTest = services =>
        {
            services.AddSingleton(SetupPdfGeneratorMock().Object);
            services.AddSingleton<IOnTaskEndingHandler>(taskEnd);
        };
        using var client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);
        string query = language is null ? "" : $"?language={language}";

        using var nextResponse = await client.PutAsync(
            $"{Org}/{App}/instances/{_instanceId}/process/next{query}",
            null
        );

        Assert.True(nextResponse.IsSuccessStatusCode, await nextResponse.Content.ReadAsStringAsync());
        // The task end runs in a workflow-engine callback; user 1337's profile language is nn.
        Assert.Equal(expected, taskEnd.Language);
    }

    private sealed class LanguageCapturingTaskEndHandler : IOnTaskEndingHandler
    {
        public string? Language { get; private set; }

        public bool ShouldRunForTask(string taskId) => true;

        public Task<HandlerResult> Execute(OnTaskEndingContext context)
        {
            Language = context.InstanceDataMutator.Language;
            return Task.FromResult<HandlerResult>(HandlerResult.Success());
        }
    }

    [Fact]
    public async Task RunProcessNext_VerifyUpdatePresentationTextsAndDataValues()
    {
        // Pre-assert that pretest does not contain presentation texts or data values
        var initialInstance = await TestData.GetInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
        Assert.Null(initialInstance.DataValues);
        Assert.Null(initialInstance.PresentationTexts);

        // Setup pdf mock to avoid failing due to pof service not running.
        var pdfMock = SetupPdfGeneratorMock();
        OverrideServicesForThisTest = (services) =>
        {
            services.AddSingleton(pdfMock.Object);
        };

        using var client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);

        var nextResponse = await client.PutAsync($"{Org}/{App}/instances/{_instanceId}/process/next", null);
        var nextResponseContent = await nextResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(nextResponseContent);
        nextResponse.Should().HaveStatusCode(HttpStatusCode.OK);

        // Post assert that after process next the instance contains presentation texts and data values
        var instance = await TestData.GetInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
        Assert.Equal(new Dictionary<string, string>() { ["tag-with-attribute"] = "tagvalue" }, instance.DataValues);
        Assert.Equal(new Dictionary<string, string>() { ["Navn"] = "Per Olsen" }, instance.PresentationTexts);
    }

    [Fact]
    public async Task RunProcessNext_ReturnInstance_DescribesTheReloadedProcess()
    {
        // process/next returns once the chain parks, so the chain can finish before the instance is reloaded.
        // The response must then describe the reloaded process, not the state the transition committed.
        var committed = (await TestData.GetInstance(Org, App, InstanceOwnerPartyId, _instanceGuid)).Process;
        var processEngine = new Mock<IProcessEngine>(MockBehavior.Strict);
        processEngine
            .Setup(p => p.Next(It.IsAny<ProcessNextRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                string path = TestData.GetInstancePath(Org, App, InstanceOwnerPartyId, _instanceGuid);
                JsonNode root =
                    JsonNode.Parse(await File.ReadAllTextAsync(path)) ?? throw new InvalidOperationException();
                JsonObject process = root["process"] as JsonObject ?? throw new InvalidOperationException();
                process["currentTask"] = null;
                process["endEvent"] = "EndEvent_1";
                process["ended"] = DateTime.UtcNow;
                await File.WriteAllTextAsync(path, root.ToJsonString());
                return new ProcessChangeResult
                {
                    Success = true,
                    ProcessStateChange = new ProcessStateChange { NewProcessState = committed },
                };
            });
        OverrideServicesForThisTest = services => services.AddSingleton(processEngine.Object);
        using var client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);

        using var response = await client.PutAsync(
            $"{Org}/{App}/instances/{_instanceId}/process/next?returnInstance=true",
            null
        );

        response.Should().HaveStatusCode(HttpStatusCode.OK);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement process = body.RootElement.GetProperty("process");
        Assert.Equal("EndEvent_1", process.GetProperty("endEvent").GetString());
        Assert.True(
            !process.TryGetProperty("currentTask", out JsonElement currentTask)
                || currentTask.ValueKind == JsonValueKind.Null
        );
    }

    [Theory]
    [InlineData(false, false, HttpStatusCode.OK)]
    [InlineData(false, true, HttpStatusCode.Accepted)]
    [InlineData(true, false, HttpStatusCode.OK)]
    [InlineData(true, true, HttpStatusCode.Accepted)]
    public async Task RunProcessNext_AnswersAcceptedWhileTheWorkflowChainIsParked(
        bool returnInstance,
        bool parked,
        HttpStatusCode expected
    )
    {
        // A parked chain goes on without the request: the body is the same process state either way.
        var committed = (await TestData.GetInstance(Org, App, InstanceOwnerPartyId, _instanceGuid)).Process;
        var processEngine = new Mock<IProcessEngine>(MockBehavior.Strict);
        processEngine
            .Setup(p => p.Next(It.IsAny<ProcessNextRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new ProcessChangeResult
                {
                    Success = true,
                    ProcessStateChange = new ProcessStateChange { NewProcessState = committed },
                    WorkflowParked = parked,
                }
            );
        OverrideServicesForThisTest = services => services.AddSingleton(processEngine.Object);
        using var client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);

        using var response = await client.PutAsync(
            $"{Org}/{App}/instances/{_instanceId}/process/next?returnInstance={returnInstance.ToString().ToLowerInvariant()}",
            null
        );

        response.Should().HaveStatusCode(expected);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement process = returnInstance ? body.RootElement.GetProperty("process") : body.RootElement;
        Assert.Equal(
            committed.CurrentTask.ElementId,
            process.GetProperty("currentTask").GetProperty("elementId").GetString()
        );
    }

    [Theory]
    [InlineData(false, HttpStatusCode.OK)]
    [InlineData(true, HttpStatusCode.Accepted)]
    public async Task ResumeCurrentTask_AnswersAcceptedWhileTheWorkflowChainIsParked(
        bool parked,
        HttpStatusCode expected
    )
    {
        var processEngine = new Mock<IProcessEngine>(MockBehavior.Strict);
        processEngine
            .Setup(p => p.ResumeCurrentTask(It.IsAny<ProcessNextRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new ProcessChangeResult
                {
                    Success = true,
                    ProcessStateChange = new ProcessStateChange(),
                    WorkflowParked = parked,
                }
            );
        OverrideServicesForThisTest = services => services.AddSingleton(processEngine.Object);
        using var client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);

        using var response = await client.PostAsync($"{Org}/{App}/instances/{_instanceId}/process/resume", null);

        response.Should().HaveStatusCode(expected);
    }

    [Fact]
    public async Task RunProcessNext_FailingValidator_ReturnsValidationErrors()
    {
        var dataValidator = new Mock<IFormDataValidator>(MockBehavior.Strict);
        dataValidator.SetupGet(v => v.NoIncrementalValidation).Returns(false);
        dataValidator.SetupGet(v => v.ShouldRunAfterRemovingHiddenData).Returns(false);
        dataValidator.Setup(v => v.DataType).Returns("*");
        dataValidator.Setup(v => v.ValidationSource).Returns("test-source");
        dataValidator
            .Setup(v =>
                v.ValidateFormData(
                    It.IsAny<Instance>(),
                    It.IsAny<DataElement>(),
                    It.IsAny<object>(),
                    It.IsAny<string>()
                )
            )
            .ReturnsAsync(
                new List<ValidationIssue>
                {
                    new()
                    {
                        Code = "test-code",
                        Description = "test-description",
                        Severity = ValidationIssueSeverity.Error,
                    },
                }
            );
        OverrideServicesForThisTest = (services) =>
        {
            services.AddSingleton(dataValidator.Object);
            services.AddTelemetrySink(
                additionalActivitySources: source => source.Name == "Microsoft.AspNetCore",
                additionalMeters: source => source.Name == "Microsoft.AspNetCore.Hosting",
                filterMetrics: metric => metric.Name == "http.server.request.duration"
            );
        };
        using var client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);
        var nextResponse = await client.PutAsync($"{Org}/{App}/instances/{_instanceId}/process/next", null);
        var nextResponseContent = await nextResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(nextResponseContent);
        nextResponse.Should().HaveStatusCode(HttpStatusCode.Conflict);
        using var document = JsonDocument.Parse(nextResponseContent);
        var issues = document.RootElement.GetProperty("validationIssues").EnumerateArray().ToList();
        issues
            .Should()
            .ContainSingle(p =>
                p.GetProperty("source").GetString() == "test-source"
                && p.GetProperty("description").GetString() == "test-description"
            );

        // Verify that the instance is not updated
        var instance = await TestData.GetInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
        instance.Process.CurrentTask.Should().NotBeNull();
        instance.Process.CurrentTask!.ElementId.Should().Be("Task_1");

        await Verify(await GetTelemetrySnapshot(numberOfActivities: 1, numberOfMetrics: 1));
    }

    [Fact]
    public async Task RunProcessNext_FailingValidator_Reject_ReturnsOk()
    {
        var dataValidator = new Mock<IFormDataValidator>(MockBehavior.Strict);
        dataValidator.SetupGet(v => v.NoIncrementalValidation).Returns(false);
        dataValidator.Setup(v => v.DataType).Returns("*");
        dataValidator.Setup(v => v.ValidationSource).Returns("test-source");
        dataValidator
            .Setup(v =>
                v.ValidateFormData(
                    It.IsAny<Instance>(),
                    It.IsAny<DataElement>(),
                    It.IsAny<object>(),
                    It.IsAny<string>()
                )
            )
            .ReturnsAsync(
                new List<ValidationIssue>
                {
                    new()
                    {
                        Code = "test-code",
                        Description = "test-description",
                        Severity = ValidationIssueSeverity.Error,
                    },
                }
            );

        OverrideServicesForThisTest = (services) =>
        {
            services.AddSingleton(dataValidator.Object);
            services.AddTelemetrySink(
                additionalActivitySources: source => source.Name == "Microsoft.AspNetCore",
                additionalMeters: source => source.Name == "Microsoft.AspNetCore.Hosting",
                filterMetrics: metric => metric.Name == "http.server.request.duration"
            );
        };

        using var client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);

        string processNextWithReject = JsonSerializer.Serialize(
            new ProcessNext() { Action = "reject" },
            _jsonSerializerOptions
        );

        using var processNextWithRejectStringContent = new StringContent(
            processNextWithReject,
            Encoding.UTF8,
            "application/json"
        );

        var nextResponse = await client.PutAsync(
            $"{Org}/{App}/instances/{_instanceId}/process/next",
            processNextWithRejectStringContent
        );

        var nextResponseContent = await nextResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(nextResponseContent);
        nextResponse.Should().HaveStatusCode(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(nextResponseContent);
        document.RootElement.EnumerateObject().Should().NotContain(p => p.Name == "validationIssues");

        var telemetry = this.Services.GetRequiredService<TelemetrySink>();
        // Verify that the instance is updated to the ended state
        var instance = await TestData.GetInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
        instance.Process.CurrentTask.Should().BeNull();
        instance.Process.EndEvent.Should().Be("EndEvent_1");

        await telemetry.WaitForServerTelemetry();
        await Verify(telemetry.GetSnapshot());
    }

    [Fact]
    public async Task RunProcessNext_DataFromHiddenComponents_GetsRemoved()
    {
        // Override config to remove hidden data
        OverrideAppSetting("AppSettings:RemoveHiddenData", "true");

        // Mock pdf generation so that the test does not fail due to pof service not running.
        var pdfMock = SetupPdfGeneratorMock();
        OverrideServicesForThisTest = (services) =>
        {
            services.AddSingleton(pdfMock.Object);
        };
        // setup data processor
        _dataProcessorMock
            .Setup(dp =>
                dp.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    _dataGuid,
                    It.IsAny<Skjema>(),
                    It.IsAny<Skjema>(),
                    It.IsAny<string?>()
                )
            )
            .Returns(Task.CompletedTask)
            .Verifiable(Times.Once);

        // create client for tests
        using var client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);
        var dataPath = TestData.GetDataBlobPath(Org, App, InstanceOwnerPartyId, _instanceGuid, _dataGuid);

        // Update hidden data value
        var serializedPatch = JsonSerializer.Serialize(
            new DataPatchRequest()
            {
                Patch = JsonPatchOperation.ParseList(
                    """
                    [
                        { "op": "add", "path": "/melding/hidden", "value": "value that is hidden" },
                        { "op": "add", "path": "/melding/hiddenNotRemove", "value": "value that is not removed" },
                        { "op": "add", "path": "/melding/hiddenPage", "value": "HiddenPage to be removed" },
                        { "op": "add", "path": "/melding/hiddenPageNotRemove", "value": "HiddenPageNotRemove to not be removed" }
                    ]
                    """
                ),
                IgnoredValidators = [],
            },
            _jsonSerializerOptions
        );
        OutputHelper.WriteLine(serializedPatch);
        using var updateDataElementContent = new StringContent(serializedPatch, Encoding.UTF8, "application/json");
        using var response = await client.PatchAsync(
            $"{Org}/{App}/instances/{InstanceOwnerPartyId}/{_instanceGuid}/data/{_dataGuid}",
            updateDataElementContent
        );
        response.Should().HaveStatusCode(HttpStatusCode.OK);

        // Verify that hidden is stored
        var dataString = await File.ReadAllTextAsync(dataPath);
        OutputHelper.WriteLine("Data before process next:");
        OutputHelper.WriteLine(dataString);
        dataString.Should().Contain("<hidden>value that is hidden</hidden>");
        dataString.Should().Contain("<hiddenNotRemove>value that is not removed</hiddenNotRemove>");
        dataString.Should().Contain("<hiddenPage>HiddenPage to be removed</hiddenPage>");
        dataString.Should().Contain("<hiddenPageNotRemove>HiddenPageNotRemove to not be removed</hiddenPageNotRemove>");

        // Run process next
        var nextResponse = await client.PutAsync($"{Org}/{App}/instances/{_instanceId}/process/next", null);
        var nextResponseContent = await nextResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(nextResponseContent);
        nextResponse.Should().HaveStatusCode(HttpStatusCode.OK);

        // Verify that the instance is updated to the ended state
        dataString = await File.ReadAllTextAsync(dataPath);
        OutputHelper.WriteLine("Data after process next:");
        OutputHelper.WriteLine(dataString);
        dataString.Should().NotContain("<hidden>value that is hidden</hidden>");
        dataString.Should().Contain("<hiddenNotRemove>value that is not removed</hiddenNotRemove>");
        dataString.Should().NotContain("<hiddenPage>HiddenPage to be removed</hiddenPage>");
        dataString.Should().Contain("<hiddenPageNotRemove>HiddenPageNotRemove to not be removed</hiddenPageNotRemove>");

        _dataProcessorMock.Verify();
    }

    /// <summary>
    /// Regression test for https://github.com/Altinn/app-lib-dotnet/issues/1865:
    /// an invalid value in a field that is hidden by an expression must not block process/next
    /// when RemoveHiddenData is enabled, because the value is removed on task completion anyway.
    /// Regression test for https://github.com/Altinn/app-lib-dotnet/issues/1913:
    /// the same applies when ValidateWithoutHiddenData is enabled, but the hidden value is kept.
    /// </summary>
    [Theory]
    [InlineData(false, false, HttpStatusCode.Conflict)]
    [InlineData(true, false, HttpStatusCode.OK)]
    [InlineData(false, true, HttpStatusCode.OK)]
    public async Task RunProcessNext_DataAnnotationsOnHiddenField_RespectsRemoveHiddenData(
        bool removeHiddenData,
        bool validateWithoutHiddenData,
        HttpStatusCode expectedStatus
    )
    {
        var validatesCleanData = removeHiddenData || validateWithoutHiddenData;
        OverrideAppSetting("AppSettings:RemoveHiddenData", removeHiddenData ? "true" : "false");
        OverrideAppSetting("AppSettings:ValidateWithoutHiddenData", validateWithoutHiddenData ? "true" : "false");

        // Mock pdf generation so that the test does not fail due to pof service not running.
        var pdfMock = SetupPdfGeneratorMock();
        OverrideServicesForThisTest = (services) =>
        {
            services.AddSingleton(pdfMock.Object);
        };
        _dataProcessorMock
            .Setup(dp =>
                dp.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    _dataGuid,
                    It.IsAny<Skjema>(),
                    It.IsAny<Skjema>(),
                    It.IsAny<string?>()
                )
            )
            .Returns(Task.CompletedTask)
            .Verifiable(Times.Once);

        using var client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);
        var dataPath = TestData.GetDataBlobPath(Org, App, InstanceOwnerPartyId, _instanceGuid, _dataGuid);

        // Enter an out-of-range value and hide the field (the "hiddenRange" component is hidden when toggle is true)
        var serializedPatch = JsonSerializer.Serialize(
            new DataPatchRequest()
            {
                Patch = JsonPatchOperation.ParseList(
                    """
                    [
                        { "op": "replace", "path": "/melding/toggle", "value": true },
                        { "op": "add", "path": "/melding/hiddenRange", "value": 999 }
                    ]
                    """
                ),
                IgnoredValidators = [],
            },
            _jsonSerializerOptions
        );
        using var updateDataElementContent = new StringContent(serializedPatch, Encoding.UTF8, "application/json");
        using var patchResponse = await client.PatchAsync(
            $"{Org}/{App}/instances/{InstanceOwnerPartyId}/{_instanceGuid}/data/{_dataGuid}",
            updateDataElementContent
        );
        var patchResponseContent = await patchResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(patchResponseContent);
        patchResponse.Should().HaveStatusCode(HttpStatusCode.OK);

        // Incremental validation reports the hidden field only when hidden data is not removed before validation
        var patchResponseModel = JsonSerializer.Deserialize<DataPatchResponse>(
            patchResponseContent,
            _jsonSerializerOptions
        );
        Assert.NotNull(patchResponseModel);
        var incrementalIssues = patchResponseModel.ValidationIssues.GetValueOrDefault(
            ValidationIssueSources.DataAnnotations,
            []
        );
        if (validatesCleanData)
        {
            Assert.DoesNotContain(incrementalIssues, i => i.Field == "melding.hiddenRange");
        }
        else
        {
            Assert.Contains(incrementalIssues, i => i.Field == "melding.hiddenRange");
        }

        // The invalid value is stored, it is only hidden
        var dataString = await File.ReadAllTextAsync(dataPath);
        OutputHelper.WriteLine("Data before process next:");
        OutputHelper.WriteLine(dataString);
        dataString.Should().Contain("<hiddenRange>999</hiddenRange>");

        using var nextResponse = await client.PutAsync($"{Org}/{App}/instances/{_instanceId}/process/next", null);
        var nextResponseContent = await nextResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(nextResponseContent);
        nextResponse.Should().HaveStatusCode(expectedStatus);

        var instance = await TestData.GetInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
        dataString = await File.ReadAllTextAsync(dataPath);
        OutputHelper.WriteLine("Data after process next:");
        OutputHelper.WriteLine(dataString);
        if (validatesCleanData)
        {
            instance.Process.CurrentTask.Should().BeNull();
            instance.Process.EndEvent.Should().Be("EndEvent_1");
            if (removeHiddenData)
            {
                // The hidden value was removed by the finalizer
                dataString.Should().NotContain("<hiddenRange>");
            }
            else
            {
                // Only validation ignored the hidden value, so it is kept
                dataString.Should().Contain("<hiddenRange>999</hiddenRange>");
            }
        }
        else
        {
            using var document = JsonDocument.Parse(nextResponseContent);
            var issues = document.RootElement.GetProperty("validationIssues").EnumerateArray().ToList();
            issues
                .Should()
                .ContainSingle(p =>
                    p.GetProperty("source").GetString() == ValidationIssueSources.DataAnnotations
                    && p.GetProperty("field").GetString() == "melding.hiddenRange"
                );
            instance.Process.CurrentTask.Should().NotBeNull();
            instance.Process.CurrentTask!.ElementId.Should().Be("Task_1");
            dataString.Should().Contain("<hiddenRange>999</hiddenRange>");
        }

        _dataProcessorMock.Verify();
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("copyDataType", null)]
    [InlineData(null, "secretRead")]
    [InlineData("copyDataType", "secretRead")]
    public async Task RunProcessNext_ShadowFields_GetsRemoved(string? saveToDataType, string? actionRequiredToRead)
    {
        // Mock pdf generation so that the test does not fail due to pof service not running.
        var pdfMock = SetupPdfGeneratorMock();
        OverrideServicesForThisTest = (services) =>
        {
            services.AddSingleton(pdfMock.Object);
            services.AddSingleton(
                AppFilesMutationHook.ApplicationMetadata(appMetadata =>
                {
                    var defaultDataType = appMetadata.DataTypes.Single(dt => dt.Id == "default");
                    defaultDataType.ActionRequiredToRead = actionRequiredToRead;
                    defaultDataType.AppLogic.ShadowFields = new() { Prefix = "SF_", SaveToDataType = saveToDataType };

                    if (saveToDataType is not null)
                        appMetadata.DataTypes.Add(
                            new DataType()
                            {
                                Id = saveToDataType,
                                TaskIds = ["Task_1"],
                                AppLogic = new() { ClassRef = defaultDataType.AppLogic.ClassRef },
                            }
                        );
                })
            );
        };
        // setup data processor
        _dataProcessorMock
            .Setup(dp =>
                dp.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    _dataGuid,
                    It.IsAny<Skjema>(),
                    It.IsAny<Skjema>(),
                    It.IsAny<string?>()
                )
            )
            .Returns(Task.CompletedTask)
            .Verifiable(Times.Once);

        // create client for tests
        using var client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);

        // Update hidden data value
        var serializedPatch = JsonSerializer.Serialize(
            new DataPatchRequest()
            {
                Patch = JsonPatchOperation.ParseList(
                    """
                    [
                        { "op": "add", "path": "/melding/SF_test", "value": "value that is in shadow field" }
                    ]
                    """
                ),
                IgnoredValidators = [],
            },
            _jsonSerializerOptions
        );
        OutputHelper.WriteLine(serializedPatch);
        using var updateDataElementContent = new StringContent(serializedPatch, Encoding.UTF8, "application/json");
        using var response = await client.PatchAsync(
            $"{Org}/{App}/instances/{InstanceOwnerPartyId}/{_instanceGuid}/data/{_dataGuid}",
            updateDataElementContent
        );
        response.Should().HaveStatusCode(HttpStatusCode.OK);

        // Verify that hidden is stored
        var dataPath = TestData.GetDataBlobPath(Org, App, InstanceOwnerPartyId, _instanceGuid, _dataGuid);
        var dataString = await File.ReadAllTextAsync(dataPath);
        OutputHelper.WriteLine("Data before process next:");
        OutputHelper.WriteLine(dataString);
        dataString.Should().Contain("<SF_test>value that is in shadow field</SF_test>");

        // Run process next
        using var nextResponse = await client.PutAsync($"{Org}/{App}/instances/{_instanceId}/process/next", null);
        var nextResponseContent = await nextResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(nextResponseContent);
        nextResponse.Should().HaveStatusCode(HttpStatusCode.OK);

        // Get data path if the data element with shadow fields removed is saved to another data type
        if (saveToDataType is not null)
        {
            var instanceClient = Services.GetRequiredService<IInstanceClient>();
            var instance = await instanceClient.GetInstance(
                App,
                Org,
                InstanceOwnerPartyId,
                _instanceGuid,
                authenticationMethod: null,
                CancellationToken.None
            );
            var copyDataGuid = Guid.Parse(instance.Data.Single(de => de.DataType == saveToDataType).Id);
            dataPath = TestData.GetDataBlobPath(Org, App, InstanceOwnerPartyId, _instanceGuid, copyDataGuid);
        }
        // Verify that the instance is updated to the ended state
        dataString = await File.ReadAllTextAsync(dataPath);
        OutputHelper.WriteLine("Data after process next:");
        OutputHelper.WriteLine(dataString);
        dataString.Should().NotContain("<SF_test>value that is in shadow field</SF_test>");
        dataString.Should().Contain("<name>Per Olsen</name>");

        _dataProcessorMock.Verify();
    }

    [Fact]
    public async Task RunProcessNext_NonErrorValidations_ReturnsOk()
    {
        var dataValidator = new Mock<IFormDataValidator>(MockBehavior.Strict);
        dataValidator.SetupGet(v => v.NoIncrementalValidation).Returns(false);
        dataValidator.SetupGet(v => v.ShouldRunAfterRemovingHiddenData).Returns(false);
        dataValidator.Setup(v => v.DataType).Returns("*");
        dataValidator.Setup(v => v.ValidationSource).Returns("test-source");
        dataValidator
            .Setup(v =>
                v.ValidateFormData(
                    It.IsAny<Instance>(),
                    It.IsAny<DataElement>(),
                    It.IsAny<object>(),
                    It.IsAny<string>()
                )
            )
            .ReturnsAsync(
                new List<ValidationIssue>
                {
                    new()
                    {
                        Code = "test-success",
                        Description = "test-success-description",
                        Severity = ValidationIssueSeverity.Success,
                    },
                    new()
                    {
                        Code = "test-fixed",
                        Description = "test-fixed-description",
                        Severity = ValidationIssueSeverity.Fixed,
                    },
                    new()
                    {
                        Code = "test-informational",
                        Description = "test-informational-description",
                        Severity = ValidationIssueSeverity.Informational,
                    },
                    new()
                    {
                        Code = "test-warning",
                        Description = "test-warning-description",
                        Severity = ValidationIssueSeverity.Warning,
                    },
                }
            );
        var pdfMock = SetupPdfGeneratorMock();
        OverrideServicesForThisTest = (services) =>
        {
            services.AddSingleton(dataValidator.Object);
            services.AddSingleton(pdfMock.Object);
        };
        using var client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);
        var nextResponse = await client.PutAsync($"{Org}/{App}/instances/{_instanceId}/process/next", null);
        var nextResponseContent = await nextResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(nextResponseContent);
        nextResponse.Should().HaveStatusCode(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(nextResponseContent);
        document.RootElement.EnumerateObject().Should().NotContain(p => p.Name == "validationIssues");

        // Verify that the instance is updated to the ended state
        var instance = await TestData.GetInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
        instance.Process.CurrentTask.Should().BeNull();
        instance.Process.EndEvent.Should().Be("EndEvent_1");
    }

    [Fact]
    public async Task RunProcessNext_ToTheEndEvent_CountsTheProcessEndOnce()
    {
        var pdfMock = SetupPdfGeneratorMock();
        OverrideServicesForThisTest = (services) => services.AddSingleton(pdfMock.Object);
        using var client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);
        // This host's own library meter: other test hosts have meters of the same name.
        var libraryMeter = Services.GetRequiredService<Telemetry>().LibraryMeter;
        var measurements = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (
                ReferenceEquals(instrument.Meter, libraryMeter)
                && instrument.Name.StartsWith("altinn.app_lib.processes.")
            )
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, _, _) => measurements.Enqueue(instrument.Name));
        listener.SetMeasurementEventCallback<double>((instrument, _, _, _) => measurements.Enqueue(instrument.Name));
        listener.Start();

        var nextResponse = await client.PutAsync($"{Org}/{App}/instances/{_instanceId}/process/next", null);
        nextResponse.Should().HaveStatusCode(HttpStatusCode.OK);

        var instance = await TestData.GetInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
        instance.Process.EndEvent.Should().Be("EndEvent_1");
        // Counted in the callback that committed the end, once, and not as a start.
        measurements.Should().BeEquivalentTo(["altinn.app_lib.processes.ended", "altinn.app_lib.processes.duration"]);
    }

    [Fact]
    public async Task RunNextWithAction_WhenActionIsNotDefinedInBpmn_ReturnsOk()
    {
        var pdfMock = SetupPdfGeneratorMock();
        OverrideServicesForThisTest = (services) =>
        {
            services.AddSingleton(pdfMock.Object);
        };
        using var client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);
        using var content = new StringContent(
            """{"action": "unknown-action_not_in_bpmn_task"}""",
            Encoding.UTF8,
            "application/json"
        );
        var nextResponse = await client.PutAsync($"{Org}/{App}/instances/{_instanceId}/process/next", content);
        var nextResponseContent = await nextResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(nextResponseContent);
        nextResponse.Should().HaveStatusCode(HttpStatusCode.OK);

        // Verify that the instance is updated to the ended state
        var instance = await TestData.GetInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
        instance.Process.CurrentTask.Should().BeNull();
        instance.Process.EndEvent.Should().Be("EndEvent_1");
    }

    [Fact]
    public async Task NextElement_ForAnOrganizationThatIsNotAServiceOwner_ReturnsForbidden()
    {
        using var client = GetRootedClient(Org, App);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            AuthorizationSchemes.Bearer,
            TestAuthentication.GetOrgToken()
        );

        using var response = await client.PutAsync($"{Org}/{App}/instances/{_instanceId}/process/next", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Contains("Use a system user", problem.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task RunNextWithAction_WhenActionIsNotAuthorized_ReturnsUnauthorized()
    {
        var pdfMock = SetupPdfGeneratorMock();
        OverrideServicesForThisTest = (services) =>
        {
            services.AddSingleton(pdfMock.Object);
        };
        await TestData.SetProcessStatus(Org, App, InstanceOwnerPartyId, _instanceGuid, ProcessStatus.Processing);
        using var client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);
        using var content = new StringContent(
            """{"action": "action_defined_in_bpmn_but_unauthorized"}""",
            Encoding.UTF8,
            "application/json"
        );
        var nextResponse = await client.PutAsync($"{Org}/{App}/instances/{_instanceId}/process/next", content);
        var nextResponseContent = await nextResponse.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(nextResponseContent);
        nextResponse.Should().HaveStatusCode(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ProcessHistory_UpstreamFailureKeepsTheResponseBodyOffTheRequestSpan()
    {
        OverrideServicesForThisTest = services =>
            services.AddTelemetrySink(additionalActivitySources: source => source.Name == "Microsoft.AspNetCore");
        SendAsync = _ =>
            Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("sensitive response") }
            );
        using var client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);
        using var response = await client.GetAsync(
            $"/{Org}/{App}/instances/{InstanceOwnerPartyId}/{_instanceGuid}/process/history"
        );
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);

        var snapshot = await GetTelemetrySnapshot(numberOfActivities: 1, numberOfMetrics: 0);
        var request = Assert.Single(snapshot.Activities!, a => a.Kind == System.Diagnostics.ActivityKind.Server);
        Assert.Equal(
            "Failed to retrieve process history.",
            Assert.Single(request.Tags, t => t.Key == "altinn.problem.title").Value
        );
        Assert.DoesNotContain(
            request.Tags,
            t => t.Value?.ToString()?.Contains("sensitive response", StringComparison.Ordinal) == true
        );
    }

    [Fact]
    public async Task ProcessHistory_ShouldReturnProcessHistory()
    {
        var start = "2024-10-16T10:33:54.935732Z";
        var processList = new ProcessHistoryList()
        {
            ProcessHistory = [new() { ElementId = "Task_1", Started = DateTime.Parse(start).ToUniversalTime() }],
        };
        SendAsync = message =>
        {
            ArgumentNullException.ThrowIfNull(message.RequestUri);
            message
                .RequestUri.PathAndQuery.Should()
                .Be($"/storage/api/v1/instances/{InstanceOwnerPartyId}/{_instanceGuid}/process/history");
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonConvert.SerializeObject(processList)), // Api uses Newtonsoft.Json
                }
            );
        };
        HttpClient client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);
        string url = $"/{Org}/{App}/instances/{InstanceOwnerPartyId}/{_instanceGuid}/process/history";

        HttpResponseMessage response = await client.GetAsync(url);

        var content = await response.Content.ReadAsStringAsync();

        response.Should().HaveStatusCode(HttpStatusCode.OK);
        content
            .Should()
            .Be(
                $$"""{"processHistory":[{"eventType":null,"elementId":"Task_1","occured":null,"started":"{{start}}","ended":null,"performedBy":null}]}"""
            );
    }

    [Theory]
    [InlineData(ProcessStatus.Processing)]
    public async Task NextElement_WhenProcessStatusBlocks_ReturnsSharedProblem(ProcessStatus processStatus)
    {
        var processEngineMock = new Mock<Altinn.App.Core.Internal.Process.IProcessEngine>(MockBehavior.Strict);
        processEngineMock
            .Setup(engine =>
                engine.Next(
                    It.IsAny<Altinn.App.Core.Models.Process.ProcessNextRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new Altinn.App.Core.Models.Process.ProcessChangeResult
                {
                    Success = false,
                    ErrorType = Altinn.App.Core.Models.Process.ProcessErrorType.Conflict,
                    ErrorTitle = "Instance mutation blocked.",
                    ErrorMessage =
                        $"The instance cannot be changed while its process status is '{processStatus.ToString().ToLowerInvariant()}'.",
                    BlockingProcessStatus = processStatus,
                }
            );
        using HttpClient client = GetClientWithProcessEngine(processEngineMock);

        using HttpResponseMessage response = await client.PutAsync(
            $"{Org}/{App}/instances/{_instanceId}/process/next",
            null
        );

        await ProcessStatusProblemAssertions.AssertResponse(response, processStatus);
    }

    [Fact]
    public async Task NextElement_WhenTheActionHandlerRejectsTheRequest_ReturnsBadRequest()
    {
        var processEngineMock = new Mock<Altinn.App.Core.Internal.Process.IProcessEngine>(MockBehavior.Strict);
        processEngineMock
            .Setup(engine =>
                engine.Next(
                    It.IsAny<Altinn.App.Core.Models.Process.ProcessNextRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new Altinn.App.Core.Models.Process.ProcessChangeResult
                {
                    Success = false,
                    ErrorType = Altinn.App.Core.Models.Process.ProcessErrorType.BadRequest,
                    ErrorMessage = "The action needs a reason.",
                }
            );
        using HttpClient client = GetClientWithProcessEngine(processEngineMock);

        using HttpResponseMessage response = await client.PutAsync(
            $"{Org}/{App}/instances/{_instanceId}/process/next",
            null
        );

        response.Should().HaveStatusCode(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>();
        Assert.Equal("The action needs a reason.", problem?.Detail);
    }

    [Fact]
    public async Task Next_WhenAnEarlierWorkflowHasFailed_ReturnsResumeRequired()
    {
        // The call is not checked against earlier workflows up front. Its acquire queues behind the failed one, which
        // condemns it without running, and the call reports the task as needing a resume.
        var workflowEngineService = new Mock<IWorkflowEngineService>(MockBehavior.Strict);
        workflowEngineService
            .Setup(service =>
                service.EnqueueAndWaitForProcessNext(
                    It.Is<Instance>(instance => instance.Id == _instanceId),
                    It.IsAny<StorageVersionMetadata>(),
                    It.IsAny<string>(),
                    It.IsAny<ProcessStateChange>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (
                    Instance instance,
                    StorageVersionMetadata versions,
                    string _,
                    ProcessStateChange _,
                    string? _,
                    CancellationToken _
                ) =>
                    new ProcessNextWorkflowResult(
                        instance,
                        versions,
                        new ProcessNextWorkflowFailure(
                            new Altinn.App.Core.Models.Process.WorkflowFailure
                            {
                                Kind = Altinn.App.Core.Models.Process.WorkflowFailureKind.DependencyFailed,
                                WorkflowId = Guid.NewGuid(),
                            },
                            ProcessStateCommitted: false
                        )
                    )
            );
        OverrideServicesForThisTest = services =>
        {
            services.RemoveAll<IWorkflowEngineService>();
            services.AddSingleton(workflowEngineService.Object);
        };
        using HttpClient client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);

        using HttpResponseMessage response = await client.PutAsync(
            $"{Org}/{App}/instances/{_instanceId}/process/next",
            null
        );

        response.Should().HaveStatusCode(HttpStatusCode.Conflict);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        document.RootElement.GetProperty("processNextState").GetString().Should().Be("resumeRequired");
        document.RootElement.TryGetProperty("workflowFailure", out _).Should().BeFalse();
        workflowEngineService.VerifyAll();
        workflowEngineService.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Next_WhenTheProcessDidNotMoveOn_ReturnsInstanceChangedConflict()
    {
        // The acquire lost to a newer change, so its workflow settled without a transition and the instance is still
        // on the task this request acted on.
        var workflowEngineService = new Mock<IWorkflowEngineService>(MockBehavior.Strict);
        workflowEngineService
            .Setup(service =>
                service.EnqueueAndWaitForProcessNext(
                    It.Is<Instance>(instance => instance.Id == _instanceId),
                    It.IsAny<StorageVersionMetadata>(),
                    It.IsAny<string>(),
                    It.IsAny<ProcessStateChange>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (
                    Instance instance,
                    StorageVersionMetadata versions,
                    string _,
                    ProcessStateChange _,
                    string? _,
                    CancellationToken _
                ) => new ProcessNextWorkflowResult(instance, versions, Failure: null)
            );
        OverrideServicesForThisTest = services =>
        {
            services.RemoveAll<IWorkflowEngineService>();
            services.AddSingleton(workflowEngineService.Object);
        };
        using HttpClient client = GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);

        using HttpResponseMessage response = await client.PutAsync(
            $"{Org}/{App}/instances/{_instanceId}/process/next",
            null
        );

        response.Should().HaveStatusCode(HttpStatusCode.Conflict);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        document.RootElement.GetProperty("processNextState").GetString().Should().Be("instanceChanged");
        document.RootElement.TryGetProperty("workflowFailure", out _).Should().BeFalse();
        workflowEngineService.VerifyAll();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Transition_PropagatesCallerCancellation(bool resume)
    {
        using var caller = new CancellationTokenSource();
        var cancellation = new OperationCanceledException(caller.Token);
        var engine = new Mock<IProcessEngine>(MockBehavior.Strict);
        var operation = resume
            ? engine.Setup(e => e.ResumeCurrentTask(It.IsAny<ProcessNextRequest>(), caller.Token))
            : engine.Setup(e => e.Next(It.IsAny<ProcessNextRequest>(), caller.Token));
        operation.Callback(() => caller.Cancel()).ThrowsAsync(cancellation);

        using var client = GetClientWithProcessEngine(engine);
        await using var scope = Services.CreateAsyncScope();
        var controller = ActivatorUtilities.CreateInstance<ProcessController>(scope.ServiceProvider);
        controller.ControllerContext.HttpContext = new DefaultHttpContext
        {
            RequestServices = scope.ServiceProvider,
            RequestAborted = caller.Token,
        };

        var thrown = await Record.ExceptionAsync(async () =>
        {
            if (resume)
                await controller.ResumeCurrentTask(Org, App, InstanceOwnerPartyId, _instanceGuid, caller.Token);
            else
                await controller.NextElement(Org, App, InstanceOwnerPartyId, _instanceGuid, caller.Token);
        });
        Assert.Same(cancellation, thrown);
    }

    [Fact]
    public async Task NextElement_WhenEngineRejectsDifferentBodyForSameVersionKey_ReturnsConflict()
    {
        var processEngineMock = new Mock<Altinn.App.Core.Internal.Process.IProcessEngine>(MockBehavior.Strict);
        processEngineMock
            .Setup(engine =>
                engine.Next(
                    It.IsAny<Altinn.App.Core.Models.Process.ProcessNextRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(
                Altinn.App.Core.Internal.WorkflowEngine.WorkflowSubmissionFailedException.NotAccepted(
                    "Engine idempotency conflict.",
                    HttpStatusCode.Conflict,
                    _instanceGuid.ToString()
                )
            );
        using HttpClient client = GetClientWithProcessEngine(processEngineMock);

        using HttpResponseMessage response = await client.PutAsync(
            $"{Org}/{App}/instances/{_instanceId}/process/next",
            null
        );
        string responseContent = await response.Content.ReadAsStringAsync();

        response.Should().HaveStatusCode(HttpStatusCode.Conflict);
        using JsonDocument document = JsonDocument.Parse(responseContent);
        document.RootElement.GetProperty("title").GetString().Should().Be("Concurrent process transition attempt.");
        document.RootElement.GetProperty("detail").GetString().Should().Contain("Refresh");
        document.RootElement.GetProperty("processNextState").GetString().Should().Be("concurrentTransition");
    }

    // process/resume now enqueues a workflow keyed like process/next on the instance version, so it meets the same
    // engine idempotency conflict process/next answers as a 409 concurrentTransition.
    [Fact]
    public async Task ResumeCurrentTask_WhenEngineRejectsDifferentBodyForSameVersionKey_ReturnsConflict()
    {
        var processEngineMock = new Mock<Altinn.App.Core.Internal.Process.IProcessEngine>(MockBehavior.Strict);
        processEngineMock
            .Setup(engine =>
                engine.ResumeCurrentTask(
                    It.IsAny<Altinn.App.Core.Models.Process.ProcessNextRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(
                Altinn.App.Core.Internal.WorkflowEngine.WorkflowSubmissionFailedException.NotAccepted(
                    "Engine idempotency conflict.",
                    HttpStatusCode.Conflict,
                    _instanceGuid.ToString()
                )
            );
        using HttpClient client = GetClientWithProcessEngine(processEngineMock);

        using HttpResponseMessage response = await client.PostAsync(
            $"{Org}/{App}/instances/{_instanceId}/process/resume",
            null
        );
        string responseContent = await response.Content.ReadAsStringAsync();

        response.Should().HaveStatusCode(HttpStatusCode.Conflict);
        using JsonDocument document = JsonDocument.Parse(responseContent);
        document.RootElement.GetProperty("processNextState").GetString().Should().Be("concurrentTransition");
    }

    private HttpClient GetClientWithProcessEngine(
        Mock<Altinn.App.Core.Internal.Process.IProcessEngine> processEngineMock
    ) =>
        GetRootedUserClient(
            Org,
            App,
            1337,
            InstanceOwnerPartyId,
            configureServices: services =>
            {
                services.RemoveAll<Altinn.App.Core.Internal.Process.IProcessEngine>();
                services.AddSingleton(processEngineMock.Object);
            }
        );

    private static Mock<IPdfGeneratorClient> SetupPdfGeneratorMock()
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
        return pdfMock;
    }

    //TODO: replace this assertion with a proper one once fluentassertions has a json compare feature scheduled for v7 https://github.com/fluentassertions/fluentassertions/issues/2205
    private static void CompareResult<T>(string expectedString, string actualString)
    {
        T? expected = JsonSerializer.Deserialize<T>(expectedString);
        T? actual = JsonSerializer.Deserialize<T>(actualString);
        actual.Should().BeEquivalentTo(expected);
    }
}
