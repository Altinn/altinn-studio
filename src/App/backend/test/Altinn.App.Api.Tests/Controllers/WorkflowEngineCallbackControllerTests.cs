using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.App.Api.Controllers;
using Altinn.App.Api.Infrastructure.Authentication;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Action;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Payment.Processors;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Events;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Process.ProcessTasks;
using Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.AltinnEvents;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.ProcessEnd;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskAbandon;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskEnd;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskStart;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Process;
using Altinn.App.Tests.Common;
using Altinn.App.Tests.Common.Auth;
using Altinn.App.Tests.Common.Fixtures;
using Altinn.App.Tests.Common.Mocks;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Immutable = Altinn.App.Core.Models.Immutable;
using NewtonsoftJson = Newtonsoft.Json.JsonConvert;

namespace Altinn.App.Api.Tests.Controllers;

public class WorkflowEngineCallbackControllerTests
{
    private const int InstanceOwnerPartyId = 123456;
    private static readonly Actor DefaultActor = new()
    {
        UserId = 42,
        AuthenticationLevel = 2,
        Language = "nb",
    };
    private const string DataTypeId = "task-data";
    private const string ContentType = "application/json";

    [Fact]
    public async Task ExecuteCommand_AcquireWithPayload_SavesThenEnqueuesThePreparedTransitionDependingOnTheWorkflow()
    {
        var referenceTime = new DateTimeOffset(2025, 3, 14, 9, 26, 53, TimeSpan.Zero);
        var workflowEngineService = new Mock<IWorkflowEngineService>(MockBehavior.Strict);
        ControllerSetup? setup = null;
        workflowEngineService
            .Setup(service =>
                service.EnqueueDependentProcessNext(
                    It.IsAny<Instance>(),
                    It.IsAny<ProcessStateChange>(),
                    It.IsAny<Guid>(),
                    "acquire-chain",
                    It.IsAny<string>(),
                    It.IsAny<Actor>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<Instance, ProcessStateChange, Guid, string, string, Actor, string?, CancellationToken>(
                (instance, transition, dependency, _, state, actor, _, _) =>
                {
                    Assert.Equal(setup!.WorkflowId, dependency);
                    Assert.Equal(42, actor.UserId);
                    Assert.Equal(ProcessStatus.Processing, instance.Process!.Status);
                    Assert.Equal("Task_1", transition.OldProcessState?.CurrentTask?.ElementId);
                    Assert.Equal("Task_2", transition.NewProcessState?.CurrentTask?.ElementId);
                    Assert.All(transition.Events!, e => Assert.Equal(referenceTime.UtcDateTime, e.Created));
                    var mutation = DeserializeMutationRequest(
                        Assert.Single(GetMutationRequests(setup!.Services)).RequestBody!
                    );
                    Assert.Equal(ProcessStatus.Idle, mutation.ExpectedProcessStatus);
                    Assert.Equal(ProcessStatus.Processing, mutation.ProcessState!.State!.Status);
                    var saved = setup.DeserializeState(state);
                    Assert.Equal(2, saved.InstanceVersion);
                    Assert.Equal(2, saved.ProcessStateVersion);
                    Assert.Equal("Task_1", saved.Instance.Process!.CurrentTask.ElementId);
                    Assert.Equal(ProcessStatus.Processing, saved.Instance.Process.Status);
                    var (storedInstance, _) = setup.Services.Storage.GetInstanceAndData(
                        InstanceOwnerPartyId,
                        setup.InstanceGuid
                    );
                    Assert.Equal(ProcessStatus.Processing, storedInstance.Process!.Status);
                }
            )
            .ReturnsAsync(Guid.NewGuid());
        setup = CreateSetup(services =>
        {
            services.Services.AddSingleton(workflowEngineService.Object);
        });
        await using (setup)
        {
            var response = await setup.Execute(
                ProcessingStatusAcquirer.Key,
                Guid.NewGuid(),
                setup.CreateAcquirePayload(),
                referenceTime,
                collectionKey: "acquire-chain"
            );
            Assert.IsType<OkObjectResult>(response);
            workflowEngineService.VerifyAll();
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ExecuteCommand_AcquireContinuation_LostAcknowledgment_RecoversAcceptedWorkflow(
        bool rotateSigningSecret,
        bool updateMetadata
    )
    {
        var clock = new CallbackClock(DateTimeOffset.UtcNow);
        var referenceTime = clock.GetUtcNow().AddMinutes(-1);
        var requests = new List<WorkflowEnqueueRequest>();
        string? acceptedKey = null;
        Guid continuationId = Guid.NewGuid();
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c =>
                c.EnqueueWorkflows(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string?>(),
                    It.IsAny<WorkflowEnqueueRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns<string, string, string?, WorkflowEnqueueRequest, CancellationToken>(
                (_, key, _, request, _) =>
                {
                    requests.Add(request);
                    if (requests.Count == 1)
                    {
                        acceptedKey = key;
                        // The engine persisted W2, but its response did not reach the callback.
                        return Task.FromException<WorkflowEnqueueResponse.Accepted>(
                            new HttpRequestException("Response lost")
                        );
                    }
                    Assert.Equal(acceptedKey, key);
                    // Match the real engine's idempotency contract: only the OUTER context is excluded.
                    // Comparing the exact hashed bytes catches timestamps, nested JWTs and state signatures.
                    byte[] original = JsonSerializer.SerializeToUtf8Bytes(requests[0] with { Context = null });
                    byte[] replay = JsonSerializer.SerializeToUtf8Bytes(request with { Context = null });
                    if (rotateSigningSecret || updateMetadata)
                    {
                        Assert.NotEqual(original, replay);
                        return Task.FromException<WorkflowEnqueueResponse.Accepted>(
                            new HttpRequestException("Idempotency conflict", null, HttpStatusCode.Conflict)
                        );
                    }
                    Assert.Equal(original, replay);
                    return Task.FromResult(
                        new WorkflowEnqueueResponse.Accepted
                        {
                            Workflows =
                            [
                                new WorkflowResult { DatabaseId = continuationId, Namespace = "ttd/mocked-app" },
                            ],
                        }
                    );
                }
            );
        await using var setup = CreateSetup(
            services =>
            {
                services.AppSettings.RegisterEventsWithEventsComponent = true;
                services.Mock<IValidationService>();
                services.Services.AddSingleton<TimeProvider>(clock);
                services.Services.AddSingleton(client.Object);
                services.Services.AddSingleton<IWorkflowCallbackTokenGenerator, WorkflowCallbackTokenGenerator>();
                services.Services.AddSingleton<ProcessStepOptionsResolver>();
                services.Services.AddSingleton<ProcessNextRequestFactory>();
                services.Services.AddSingleton<IWorkflowEngineService, WorkflowEngineService>();
                services.Mock<IAuthenticationContext>();
            },
            (_, instance) => instance.Process!.Status = ProcessStatus.Idle
        );
        Guid stepId = Guid.NewGuid();
        string payload = setup.CreateAcquirePayload();
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            setup.Execute(ProcessingStatusAcquirer.Key, stepId, payload, referenceTime, "acquire-chain")
        );
        var accepted = new WorkflowStatusResponse
        {
            DatabaseId = continuationId,
            Namespace = "ttd/mocked-app",
            CollectionKey = "acquire-chain",
            IdempotencyKey = acceptedKey!,
            OperationId = requests[0].Workflows[0].OperationId,
            CreatedAt = referenceTime,
            OverallStatus = PersistentItemStatus.Enqueued,
            Role = WorkflowRole.Primary,
            Dependencies = new Dictionary<Guid, PersistentItemStatus>
            {
                [setup.WorkflowId] = PersistentItemStatus.Processing,
            },
            Labels = requests[0].Labels,
            InitialState = requests[0].Workflows[0].State,
            Steps = [],
        };
        client
            .Setup(c => c.ListWorkflows("ttd/mocked-app", "acquire-chain", null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync([accepted with { Dependencies = null }]);
        client
            .Setup(c => c.GetWorkflow("ttd/mocked-app", continuationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(accepted);
        clock.Advance(TimeSpan.FromSeconds(10));
        if (updateMetadata)
        {
            // Standalone metadata writes can occur without changing the process/version fence.
            var (stored, _) = setup.Services.Storage.GetInstanceAndData(InstanceOwnerPartyId, setup.InstanceGuid);
            stored.DataValues = new Dictionary<string, string> { ["background-update"] = "after-W2-acceptance" };
        }
        if (rotateSigningSecret)
        {
            var secrets = Mock.Get(setup.ServiceProvider.GetRequiredService<IWorkflowCallbackSecretProvider>());
            var original = secrets.Object.GetSigningSecret();
            var rotated = new AppCode
            {
                Id = "rotated-secret",
                Code = "another-signing-secret-long-enough",
                IssuedAt = clock.GetUtcNow(),
                ExpiresAt = original.ExpiresAt.AddDays(1),
            };
            secrets.Setup(s => s.GetSigningSecret()).Returns(rotated);
            secrets.Setup(s => s.GetValidationSecrets()).Returns([original, rotated]);
        }
        Assert.IsType<OkObjectResult>(
            await setup.Execute(ProcessingStatusAcquirer.Key, stepId, payload, referenceTime, "acquire-chain")
        );
        client.Verify(
            c => c.ListWorkflows("ttd/mocked-app", "acquire-chain", null, null, It.IsAny<CancellationToken>()),
            rotateSigningSecret || updateMetadata ? Times.Once() : Times.Never()
        );
        client.Verify(
            c => c.GetWorkflow("ttd/mocked-app", continuationId, It.IsAny<CancellationToken>()),
            rotateSigningSecret || updateMetadata ? Times.Once() : Times.Never()
        );
        Assert.Equal(2, requests.Count);
        Assert.Equal(stepId.ToString(), acceptedKey);
        Assert.NotEqual(
            requests[0].Context!.Value.GetProperty("callbackToken").GetString(),
            requests[1].Context!.Value.GetProperty("callbackToken").GetString()
        );
        var workflow = Assert.Single(requests[1].Workflows);
        Assert.Equal(setup.WorkflowId, Assert.Single(workflow.DependsOn!).Id);
        Assert.DoesNotContain(workflow.Steps, step => step.OperationId == ProcessingStatusAcquirer.Key);
        var commit = Assert.Single(workflow.Steps, step => step.OperationId == CommitProcessState.Key);
        var data = JsonSerializer.Deserialize<AppCommandData>(commit.Command.Data!.Value)!;
        var change = CommandPayloadSerializer.Deserialize<ProcessStateChangePayload>(data.Payload)!.ProcessStateChange;
        var originalCommit = Assert.Single(
            requests[0].Workflows[0].Steps,
            step => step.OperationId == CommitProcessState.Key
        );
        var originalData = Assert.IsType<AppCommandData>(
            JsonSerializer.Deserialize<AppCommandData>(Assert.IsType<JsonElement>(originalCommit.Command.Data))
        );
        Assert.Equal(originalData.Payload, data.Payload);
        Assert.All(change.Events!, e => Assert.Equal(referenceTime.UtcDateTime, e.Created));
        Assert.Equal(referenceTime.UtcDateTime, change.NewProcessState?.CurrentTask?.Started);
        var auxiliaryEnqueue = Assert.Single(workflow.Steps, step => step.OperationId == EnqueueAuxiliaryWorkflows.Key);
        var auxiliaryEnqueueData = JsonSerializer.Deserialize<AppCommandData>(auxiliaryEnqueue.Command.Data!.Value)!;
        Assert.Null(
            CommandPayloadSerializer
                .Deserialize<EnqueueAuxiliaryWorkflowsPayload>(auxiliaryEnqueueData.Payload)!
                .EnqueueRequest.Context
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ExecuteCommand_AcquireWithPayload_RequiresCollectionKey(string? collectionKey)
    {
        await using var setup = CreateSetup(_ => { });
        var response = Assert.IsType<ObjectResult>(
            await setup.Execute(
                ProcessingStatusAcquirer.Key,
                Guid.NewGuid(),
                setup.CreateAcquirePayload(),
                collectionKey: collectionKey
            )
        );
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, response.StatusCode);
        Assert.Equal("Missing Collection-Key", Assert.IsType<ProblemDetails>(response.Value).Title);
        // Refused before claiming: without a continuation, a claim would leave the instance processing.
        Assert.Empty(GetMutationRequests(setup.Services));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteCommand_AcquireWithPayload_WhenAnotherChangeGotThereFirst_CompletesWithoutContinuation(
        bool statusConflict
    )
    {
        // A process/next acquire that loses is not a failure: the workflow completes, so whatever is queued behind
        // it in the collection runs next, and the instance is left exactly as the other change left it.
        var workflowEngineService = new Mock<IWorkflowEngineService>(MockBehavior.Strict);
        await using var setup = CreateSetup(services =>
        {
            services.Services.AddSingleton(workflowEngineService.Object);
        });
        var (storedInstance, _) = setup.Services.Storage.GetInstanceAndData(InstanceOwnerPartyId, setup.InstanceGuid);
        if (statusConflict)
        {
            storedInstance.Process!.Status = ProcessStatus.Processing;
            setup.Services.Storage.EnforceExpectedProcessStatus = true;
        }
        else
        {
            setup.Services.Storage.SetStorageVersions(
                InstanceOwnerPartyId,
                setup.InstanceGuid,
                instanceVersion: 2,
                processStateVersion: 2
            );
        }

        IActionResult result = await setup.Execute(
            ProcessingStatusAcquirer.Key,
            Guid.NewGuid(),
            setup.CreateAcquirePayload(),
            collectionKey: "acquire-chain"
        );

        var response = Assert.IsType<AppCallbackResponse>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Equal(setup.State, response.State);
        Assert.Null(response.Defer);
        Assert.Equal(statusConflict ? ProcessStatus.Processing : null, storedInstance.Process!.Status);
        Assert.Single(GetMutationRequests(setup.Services));
        workflowEngineService.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExecuteCommand_AcquireWithoutPayload_DoesNotEnqueue()
    {
        var workflowEngineService = new Mock<IWorkflowEngineService>(MockBehavior.Strict);
        await using var setup = CreateSetup(services =>
        {
            services.Services.AddSingleton(workflowEngineService.Object);
        });
        Assert.IsType<OkObjectResult>(await setup.Execute(ProcessingStatusAcquirer.Key, Guid.NewGuid()));
        Assert.Single(GetMutationRequests(setup.Services));
        workflowEngineService.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(ProcessingStatusAcquirer.Key)]
    [InlineData(nameof(InstanceCreatedAltinnEvent))]
    public async Task ExecuteCommand_WithStateForAnotherInstance_RejectsBeforeActing(string commandKey)
    {
        var events = new Mock<IEventsClient>();
        await using ControllerSetup setup = CreateSetup(new InstanceCreatedAltinnEvent(events.Object));

        IActionResult result = await (setup with { InstanceGuid = Guid.NewGuid() }).Execute(
            commandKey,
            Guid.NewGuid(),
            commandKey == ProcessingStatusAcquirer.Key ? setup.CreateAcquirePayload() : null,
            collectionKey: "acquire-chain"
        );

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, objectResult.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(objectResult.Value);
        Assert.Equal("Invalid State", problem.Title);
        Assert.Equal(true, problem.Extensions["nonRetryable"]);
        events.VerifyNoOtherCalls();
        Assert.Empty(setup.Services.Storage.RequestsResponses);
    }

    /// <summary>
    /// A newer version planned a command this pod does not have. The pod leaves the state as it came, without reading
    /// it: this state is not even JSON.
    /// </summary>
    [Fact]
    public async Task ExecuteCommand_CommandThisPodDoesNotHave_DefersAndHandsBackTheStateUnread()
    {
        await using ControllerSetup setup = CreateSetup(_ => { }, createState: (_, _) => "state this pod never reads");

        IActionResult result = await setup.Execute("CommandFromANewerVersion", Guid.NewGuid());

        AppCallbackDeferral deferral = AssertDeferredWithTheStateAsItCame(result, setup.State);
        Assert.Equal(TimeSpan.FromSeconds(5), deferral.Delay);
        Assert.Contains("CommandFromANewerVersion", deferral.Reason, StringComparison.Ordinal);
        Assert.Empty(setup.Services.Storage.RequestsResponses);
    }

    public static TheoryData<string> StateThisPodCannotRead =>
        new() { "fieldFromANewerVersion", "missingRequiredField", "notJson" };

    [Theory]
    [MemberData(nameof(StateThisPodCannotRead))]
    public async Task ExecuteCommand_StateThisPodCannotRead_DefersWithoutRunningTheCommand(string unreadable)
    {
        var command = new TrackingNoOpCommand();
        await using ControllerSetup setup = CreateSetup(
            services => services.Services.AddSingleton<IWorkflowEngineCommand>(command),
            createState: UnreadableState(unreadable)
        );

        IActionResult result = await setup.Execute(command.GetKey(), Guid.NewGuid());

        AssertDeferredWithTheStateAsItCame(result, setup.State);
        Assert.False(command.Executed);
        Assert.Empty(setup.Services.Storage.RequestsResponses);
    }

    [Fact]
    public async Task ExecuteCommand_AcquireWithStateThisPodCannotRead_DefersWithoutClaimingTheInstance()
    {
        await using ControllerSetup setup = CreateSetup(
            _ => { },
            createState: UnreadableState("fieldFromANewerVersion")
        );

        IActionResult result = await setup.Execute(ProcessingStatusAcquirer.Key, Guid.NewGuid());

        AssertDeferredWithTheStateAsItCame(result, setup.State);
        Assert.Empty(GetMutationRequests(setup.Services));
    }

    /// <summary>
    /// The payload goes through the command's own deferral, which also hands back the state as it came.
    /// </summary>
    [Fact]
    public async Task ExecuteCommand_PayloadThisPodCannotRead_DefersWithoutRunningTheCommand()
    {
        var command = new PayloadCommand();
        await using ControllerSetup setup = CreateSetup(command);

        IActionResult result = await setup.Execute(
            PayloadCommand.Key,
            Guid.NewGuid(),
            """{"$type":"processTaskStage","stageIndex":0,"fieldFromANewerVersion":true}"""
        );

        AppCallbackDeferral deferral = AssertDeferredWithTheStateAsItCame(result, setup.State);
        Assert.Contains("fieldFromANewerVersion", deferral.Reason, StringComparison.Ordinal);
        Assert.False(command.Executed);
    }

    /// <summary>
    /// A newer version that adds a data type can also have added an element of it to the instance.
    /// </summary>
    [Fact]
    public async Task ExecuteCommand_PayloadThisPodCannotRead_WithADataTypeThisPodDoesNotHave_Defers()
    {
        var command = new PayloadCommand();
        await using ControllerSetup setup = CreateSetup(
            command,
            (_, instance) =>
                instance.Data.Add(
                    new DataElement { Id = Guid.NewGuid().ToString(), DataType = "dataTypeFromANewerVersion" }
                )
        );

        IActionResult result = await setup.Execute(
            PayloadCommand.Key,
            Guid.NewGuid(),
            """{"$type":"processTaskStage","stageIndex":0,"fieldFromANewerVersion":true}"""
        );

        AssertDeferredWithTheStateAsItCame(result, setup.State);
        Assert.False(command.Executed);
    }

    [Theory]
    [MemberData(nameof(StateThisPodCannotRead))]
    public async Task ExecuteCommand_SnapshotCommandWithStateThisPodCannotRead_DefersWithoutRunningTheCommand(
        string unreadable
    )
    {
        var events = new Mock<IEventsClient>(MockBehavior.Strict);
        await using ControllerSetup setup = CreateSetup(
            services => services.Services.AddSingleton<IWorkflowEngineCommand>(new CompletedAltinnEvent(events.Object)),
            createState: UnreadableState(unreadable)
        );

        IActionResult result = await setup.Execute(CompletedAltinnEvent.Key, Guid.NewGuid());

        AssertDeferredWithTheStateAsItCame(result, setup.State);
        Assert.Empty(events.Invocations);
    }

    [Theory]
    [InlineData("""{"$type":"mintMailbox","serviceTaskType":"fromANewerVersion","stageIndex":0}""")]
    [InlineData("""{"$type":"mintMailbox","serviceTaskType":"t","stageIndex":0,"fromANewerVersion":true}""")]
    public async Task ExecuteCommand_MintMailboxThisPodCannotRun_Defers(string payload)
    {
        await using ControllerSetup setup = CreateSetup(services =>
        {
            services.Services.AddSingleton<IWorkflowEngineClient, FakeWorkflowEngineClient>();
            services.Services.AddSingleton<IWorkflowEngineCommand, MintMailbox>();
        });

        IActionResult result = await setup.Execute(MintMailbox.Key, Guid.NewGuid(), payload, deferCount: 1);

        AppCallbackDeferral deferral = AssertDeferredWithTheStateAsItCame(result, setup.State);
        Assert.Equal(TimeSpan.FromSeconds(10), deferral.Delay);
        Assert.Contains("fromANewerVersion", deferral.Reason, StringComparison.Ordinal);
    }

    /// <summary>
    /// On the final wait check the pod still defers, so the engine fails the step once its wait budget runs out.
    /// </summary>
    [Fact]
    public async Task ExecuteCommand_CommandThisPodDoesNotHave_OnTheFinalWaitCheck_StillDefers()
    {
        await using ControllerSetup setup = CreateSetup(_ => { });

        IActionResult result = await setup.Execute("CommandFromANewerVersion", Guid.NewGuid(), isFinalWaitCheck: true);

        AssertDeferredWithTheStateAsItCame(result, setup.State);
    }

    [Fact]
    public async Task ExecuteCommand_CommandThisPodDoesNotHave_DefersLongerWithEachDeferralOfTheStep()
    {
        await using ControllerSetup setup = CreateSetup(_ => { });

        IActionResult result = await setup.Execute("CommandFromANewerVersion", Guid.NewGuid(), deferCount: 3);

        Assert.Equal(TimeSpan.FromSeconds(40), AssertDeferredWithTheStateAsItCame(result, setup.State).Delay);
    }

    private static AppCallbackDeferral AssertDeferredWithTheStateAsItCame(IActionResult result, string incomingState)
    {
        var response = Assert.IsType<AppCallbackResponse>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Same(incomingState, response.State);
        return Assert.IsType<AppCallbackDeferral>(response.Defer);
    }

    /// <summary>
    /// Signed state that a newer version could have written: with a field this pod does not know, without one it
    /// needs, or not JSON at all.
    /// </summary>
    private static Func<WorkflowStateSigner, Instance, string> UnreadableState(string unreadable) =>
        (signer, instance) =>
        {
            JsonObject state = Assert.IsType<JsonObject>(
                JsonSerializer.SerializeToNode(
                    new WorkflowCallbackState
                    {
                        Instance = instance,
                        InstanceVersion = 1,
                        ProcessStateVersion = 1,
                        FormData = [],
                    }
                )
            );
            string payload = unreadable switch
            {
                "fieldFromANewerVersion" => WithField(state, "fieldFromANewerVersion", true),
                "missingRequiredField" => WithoutField(state, "processStateVersion"),
                "notJson" => "not json",
                _ => throw new ArgumentOutOfRangeException(nameof(unreadable), unreadable, null),
            };
            return signer.Sign(payload, SigningDomain.CallbackState);
        };

    private static string WithField(JsonObject json, string name, JsonNode value)
    {
        json[name] = value;
        return json.ToJsonString();
    }

    private static string WithoutField(JsonObject json, string name)
    {
        Assert.True(json.Remove(name));
        return json.ToJsonString();
    }

    [Fact]
    public async Task ExecuteCommand_WhenUnitOfWorkHasNothingToSave_SkipsStorageMutation()
    {
        var command = new TrackingNoOpCommand();
        await using ControllerSetup setup = CreateSetup(command);

        IActionResult result = await setup.Execute(command.GetKey(), stepId: Guid.NewGuid());

        var ok = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<AppCallbackResponse>(ok.Value);
        Assert.NotNull(response.State);
        Assert.True(command.Executed);
        Assert.Empty(GetMutationRequests(setup.Services));
    }

    [Fact]
    public async Task ExecuteCommand_RestoresTheDataMutatorInTheActorsLanguage()
    {
        var command = new TrackingNoOpCommand();
        await using ControllerSetup setup = CreateSetup(command);

        IActionResult result = await setup.Execute(
            command.GetKey(),
            stepId: Guid.NewGuid(),
            actor: DefaultActor with
            {
                Language = "en",
            }
        );

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal("en", command.Language);
    }

    [Fact]
    public async Task ExecuteCommand_PdfServiceTask_RendersThePdfInTheActorsLanguage()
    {
        // A callback is a request of its own: no language query, and the caller is not the user (here a service owner,
        // whose language is nb). The PDF can only get the language the user chose from the actor.
        Uri? pdfUri = null;
        var pdfGenerator = new Mock<IPdfGeneratorClient>(MockBehavior.Strict);
        pdfGenerator
            .Setup(g =>
                g.GeneratePdf(
                    It.IsAny<Uri>(),
                    It.IsAny<string?>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<Uri, string?, StorageAuthenticationMethod?, CancellationToken>((uri, _, _, _) => pdfUri = uri)
            .ReturnsAsync(() => "%PDF"u8.ToArray());
        var processReader = new Mock<IProcessReader>();
        processReader.Setup(r => r.GetProcessTasks()).Returns([]);
        processReader
            .Setup(r => r.GetAltinnTaskExtension("PdfTask_1"))
            .Returns(
                new AltinnTaskExtension
                {
                    PdfConfiguration = new AltinnPdfConfiguration { AutoPdfTaskIds = ["Task_1"] },
                }
            );
        var processEngine = new Mock<IProcessEngine>(MockBehavior.Strict);
        processEngine
            .Setup(engine =>
                engine.EnqueueProcessNext(
                    It.IsAny<IInstanceDataAccessor>(),
                    It.IsAny<Actor>(),
                    It.IsAny<Guid>(),
                    "pdf-chain",
                    It.IsAny<string>(),
                    It.IsAny<DateTimeOffset>(),
                    null,
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);
        await using ControllerSetup setup = CreateSetup(
            services =>
            {
                services.AddDataType(
                    new DataType
                    {
                        Id = PdfService.PdfElementType,
                        AllowedContentTypes = ["application/pdf"],
                        MaxCount = 0,
                    }
                );
                services
                    .Mock<IAppResources>()
                    .Setup(r => r.GetLayoutSettingsForFolder("PdfTask_1"))
                    .Returns(null as LayoutSettings);
                services.Services.AddSingleton(pdfGenerator.Object);
                services.Services.AddSingleton(processReader.Object);
                services.Services.AddSingleton(Options.Create(new PdfGeneratorSettings()));
                services.Services.AddSingleton<IHttpContextAccessor>(
                    new HttpContextAccessor { HttpContext = new DefaultHttpContext() }
                );
                Authenticated serviceOwner = TestAuthentication.GetServiceOwnerAuthentication();
                services.Services.AddSingleton(Mock.Of<IAuthenticationContext>(a => a.Current == serviceOwner));
                services.Services.AddSingleton<IPdfService, PdfService>();
                services.Services.AddSingleton<IServiceTask, PdfServiceTask>();
                services.Services.AddSingleton(processEngine.Object);
                services.Services.AddSingleton<IWorkflowEngineCommand>(serviceProvider => new ExecuteServiceTask(
                    serviceProvider.GetRequiredService<AppImplementationFactory>(),
                    new MailboxDeliveryEnvelope(
                        serviceProvider.GetRequiredService<WorkflowStateSigner>(),
                        serviceProvider.GetRequiredService<WorkflowDataEncryptor>()
                    )
                ));
            },
            (_, instance) =>
            {
                instance.Process!.Status = ProcessStatus.Processing;
                instance.Process.CurrentTask = new ProcessElementInfo
                {
                    ElementId = "PdfTask_1",
                    AltinnTaskType = "pdf",
                };
            }
        );

        IActionResult result = await setup.Execute(
            ExecuteServiceTask.Key,
            Guid.NewGuid(),
            CommandPayloadSerializer.Serialize(new ExecuteServiceTaskPayload("pdf", ItemIndex: 0)),
            collectionKey: "pdf-chain",
            actor: DefaultActor with
            {
                Language = "en",
            }
        );

        Assert.IsType<OkObjectResult>(result);
        Assert.NotNull(pdfUri);
        Assert.Matches("[?&]lang=en(&|$)", pdfUri.AbsoluteUri);
        processEngine.VerifyAll();
    }

    [Fact]
    public async Task ExecuteCommand_ForwardsWorkflowSavePreconditionsAndNoLockHeader()
    {
        await using ControllerSetup setup = CreateSetup(
            new AddBinaryDataCommand(),
            (_, instance) => instance.Process!.Status = ProcessStatus.Processing
        );

        Guid stepId = Guid.NewGuid();
        IActionResult result = await setup.Execute(AddBinaryDataCommand.Key, stepId: stepId);

        Assert.IsType<OkObjectResult>(result);
        var mutationRequest = Assert.Single(GetMutationRequests(setup.Services));
        Assert.Equal(
            "1",
            mutationRequest
                .RequestHeaders.GetValues(StoragePreconditionHeaders.IfInstanceVersionMatchHeaderName)
                .Single()
        );
        Assert.Equal(
            "1",
            mutationRequest
                .RequestHeaders.GetValues(StoragePreconditionHeaders.IfProcessStateVersionMatchHeaderName)
                .Single()
        );
        Assert.Equal(
            stepId.ToString(),
            mutationRequest.RequestHeaders.GetValues(StoragePreconditionHeaders.IdempotencyKeyHeaderName).Single()
        );
        StorageInstanceMutationRequest mutation = DeserializeMutationRequest(mutationRequest.RequestBody!);
        Assert.Equal(ProcessStatus.Processing, mutation.ExpectedProcessStatus);
        Assert.False(mutationRequest.RequestHeaders.Contains("Altinn-Storage-Lock-Token"));
    }

    [Fact]
    public async Task ExecuteCommand_PassesExactCallbackMetadataToServiceTaskAndWorkflowOwnedSave()
    {
        Guid stepId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var executionReferenceTime = new DateTimeOffset(2026, 7, 21, 10, 30, 0, TimeSpan.FromHours(2));
        var serviceTask = new CapturingServiceTask(stageMutation: true);
        var processEngine = new Mock<IProcessEngine>(MockBehavior.Strict);
        processEngine
            .Setup(engine =>
                engine.EnqueueProcessNext(
                    It.IsAny<IInstanceDataAccessor>(),
                    It.IsAny<Actor>(),
                    It.IsAny<Guid>(),
                    "metadata-chain",
                    It.IsAny<string>(),
                    executionReferenceTime,
                    null,
                    stepId.ToString(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);
        await using ControllerSetup setup = CreateSetup(
            services =>
            {
                services.Services.AddSingleton<IServiceTask>(serviceTask);
                services.Services.AddSingleton(processEngine.Object);
                services.Services.AddSingleton<IWorkflowEngineCommand>(serviceProvider => new ExecuteServiceTask(
                    serviceProvider.GetRequiredService<AppImplementationFactory>(),
                    new MailboxDeliveryEnvelope(
                        serviceProvider.GetRequiredService<WorkflowStateSigner>(),
                        serviceProvider.GetRequiredService<WorkflowDataEncryptor>()
                    )
                ));
            },
            (_, instance) =>
            {
                instance.Process!.Status = ProcessStatus.Processing;
                instance.Process.CurrentTask = new ProcessElementInfo
                {
                    ElementId = "ServiceTask_1",
                    AltinnTaskType = CapturingServiceTask.ServiceTaskType,
                };
            }
        );
        string commandPayload = CommandPayloadSerializer.Serialize(
            new ExecuteServiceTaskPayload(CapturingServiceTask.ServiceTaskType, ItemIndex: 0)
        )!;

        IActionResult result = await setup.Execute(
            ExecuteServiceTask.Key,
            stepId,
            commandPayload,
            executionReferenceTime,
            collectionKey: "metadata-chain"
        );

        var response = Assert.IsType<AppCallbackResponse>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.NotNull(serviceTask.ReceivedContext);
        Assert.Equal(stepId, serviceTask.ReceivedContext.StepId);
        Assert.Equal(executionReferenceTime, serviceTask.ReceivedContext.ExecutionReferenceTime);
        var mutationRequest = Assert.Single(GetMutationRequests(setup.Services));
        StorageInstanceMutationRequest mutation = DeserializeMutationRequest(mutationRequest.RequestBody!);
        Assert.Equal(ProcessStatus.Processing, mutation.ExpectedProcessStatus);
        Assert.Null(mutation.ProcessState);
        Assert.Single(mutation.CreateDataElements);
        Assert.Equal(
            stepId.ToString(),
            mutationRequest.RequestHeaders.GetValues(StoragePreconditionHeaders.IdempotencyKeyHeaderName).Single()
        );
        Assert.Equal(ProcessStatus.Processing, setup.DeserializeState(response.State!).Instance.Process?.Status);
        var (storedInstance, _) = setup.Services.Storage.GetInstanceAndData(InstanceOwnerPartyId, setup.InstanceGuid);
        Assert.Equal(ProcessStatus.Processing, storedInstance.Process?.Status);
        Assert.Equal("ServiceTask_1", storedInstance.Process?.CurrentTask?.ElementId);
        processEngine.VerifyAll();
    }

    [Fact]
    public async Task ExecuteCommand_SuccessfulServiceTask_SavesStagedDataBeforeEnqueueAndKeepsProcessing()
    {
        const string action = "approve";
        const string collectionKey = "service-task-chain";
        var serviceTask = new SuccessfulServiceTask(action);
        var processEngine = new Mock<IProcessEngine>(MockBehavior.Strict);
        ControllerSetup? setup = null;
        bool enqueueObservedSavedMutation = false;
        processEngine
            .Setup(engine =>
                engine.EnqueueProcessNext(
                    It.IsAny<IInstanceDataAccessor>(),
                    It.IsAny<Actor>(),
                    It.IsAny<Guid>(),
                    collectionKey,
                    It.IsAny<string>(),
                    It.IsAny<DateTimeOffset>(),
                    action,
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<
                IInstanceDataAccessor,
                Actor,
                Guid,
                string,
                string,
                DateTimeOffset,
                string?,
                string,
                CancellationToken
            >(
                (dataAccessor, _, _, _, state, _, _, _, _) =>
                {
                    StorageClientInterceptor.RequestResponse request = Assert.Single(
                        GetMutationRequests(setup!.Services)
                    );
                    StorageInstanceMutationRequest mutation = DeserializeMutationRequest(request.RequestBody!);
                    Assert.Equal(ProcessStatus.Processing, mutation.ExpectedProcessStatus);
                    Assert.Null(mutation.ProcessState);
                    Assert.Single(mutation.CreateDataElements);
                    Assert.Equal(ProcessStatus.Processing, dataAccessor.Instance.Process?.Status);
                    Assert.Equal(ProcessStatus.Processing, setup.DeserializeState(state).Instance.Process?.Status);
                    enqueueObservedSavedMutation = true;
                }
            )
            .Returns(Task.CompletedTask);

        setup = CreateSetup(
            services =>
            {
                services.Services.AddSingleton<IServiceTask>(serviceTask);
                services.Services.AddSingleton<IWorkflowEngineCommand>(serviceProvider => new ExecuteServiceTask(
                    serviceProvider.GetRequiredService<AppImplementationFactory>(),
                    new MailboxDeliveryEnvelope(
                        serviceProvider.GetRequiredService<WorkflowStateSigner>(),
                        serviceProvider.GetRequiredService<WorkflowDataEncryptor>()
                    )
                ));
                services.Services.AddSingleton(processEngine.Object);
            },
            (_, instance) =>
            {
                instance.Process!.Status = ProcessStatus.Processing;
                instance.Process.CurrentTask = new ProcessElementInfo
                {
                    ElementId = "ServiceTask_1",
                    AltinnTaskType = SuccessfulServiceTask.ServiceTaskType,
                };
            }
        );
        await using (setup)
        {
            string payload = CommandPayloadSerializer.Serialize(
                new ExecuteServiceTaskPayload(SuccessfulServiceTask.ServiceTaskType, ItemIndex: 0)
            )!;

            IActionResult result = await setup.Execute(ExecuteServiceTask.Key, Guid.NewGuid(), payload, collectionKey);

            var response = Assert.IsType<AppCallbackResponse>(Assert.IsType<OkObjectResult>(result).Value);
            Assert.True(enqueueObservedSavedMutation);
            Assert.Equal(ProcessStatus.Processing, setup.DeserializeState(response.State!).Instance.Process?.Status);
            var (storedInstance, _) = setup.Services.Storage.GetInstanceAndData(
                InstanceOwnerPartyId,
                setup.InstanceGuid
            );
            Assert.Equal(ProcessStatus.Processing, storedInstance.Process?.Status);
            Assert.Equal("ServiceTask_1", storedInstance.Process?.CurrentTask?.ElementId);
            processEngine.VerifyAll();
        }
    }

    [Fact]
    public async Task ExecuteCommand_ConfirmCompleteOnProcessEnd_CommitsTheConfirmationAndKeepsProcessing()
    {
        var ended = new DateTime(2026, 11, 3, 8, 30, 0, DateTimeKind.Utc);
        await using ControllerSetup setup = CreateSetup(
            new ConfirmCompleteOnProcessEnd(),
            (_, instance) =>
                instance.Process = new ProcessState
                {
                    Status = ProcessStatus.Processing,
                    Ended = ended,
                    EndEvent = "EndEvent_1",
                }
        );

        IActionResult result = await setup.Execute(ConfirmCompleteOnProcessEnd.Key, Guid.NewGuid());

        var response = Assert.IsType<AppCallbackResponse>(Assert.IsType<OkObjectResult>(result).Value);
        StorageClientInterceptor.RequestResponse request = Assert.Single(GetMutationRequests(setup.Services));
        StorageInstanceMutationRequest mutation = DeserializeMutationRequest(request.RequestBody!);
        Assert.True(mutation.AddCompleteConfirmation);
        Assert.Equal(ProcessStatus.Processing, mutation.ExpectedProcessStatus);
        Assert.Null(mutation.ProcessState);
        Instance confirmed = setup.DeserializeState(response.State!).Instance;
        Assert.Equal(ProcessStatus.Processing, confirmed.Process?.Status);
        CompleteConfirmation confirmation = Assert.Single(confirmed.CompleteConfirmations);
        Assert.Equal(MockedServiceCollection.Org, confirmation.StakeholderId);
    }

    [Fact]
    public async Task ExecuteCommand_ConfirmThenRelease_WithAutoDeleteOnProcessEnd_ConfirmsWithoutDeletingAndTheReleaseHardDeletes()
    {
        var ended = new DateTime(2026, 11, 3, 8, 30, 0, DateTimeKind.Utc);
        await using ControllerSetup setup = CreateSetup(
            services =>
            {
                services.AppMetadata.AutoDeleteOnProcessEnd = true;
                services.Services.AddSingleton<IWorkflowEngineCommand>(new ConfirmCompleteOnProcessEnd());
                services.Services.AddSingleton<IWorkflowEngineCommand>(serviceProvider => new ReleaseProcessingStatus(
                    serviceProvider.GetRequiredService<IAppFiles>()
                ));
            },
            (_, instance) =>
                instance.Process = new ProcessState
                {
                    Status = ProcessStatus.Processing,
                    Ended = ended,
                    EndEvent = "EndEvent_1",
                }
        );

        Guid confirmStepId = Guid.NewGuid();
        Guid releaseStepId = Guid.NewGuid();

        IActionResult confirmResult = await setup.Execute(ConfirmCompleteOnProcessEnd.Key, confirmStepId);
        var confirmResponse = Assert.IsType<AppCallbackResponse>(Assert.IsType<OkObjectResult>(confirmResult).Value);
        IActionResult releaseResult = await (setup with { State = confirmResponse.State! }).Execute(
            ReleaseProcessingStatus.Key,
            releaseStepId
        );

        Assert.IsType<OkObjectResult>(releaseResult);
        Dictionary<string, StorageInstanceMutationRequest> mutationsByStep = GetMutationRequests(setup.Services)
            .ToDictionary(
                request =>
                    request.RequestHeaders.GetValues(StoragePreconditionHeaders.IdempotencyKeyHeaderName).Single(),
                request => DeserializeMutationRequest(request.RequestBody!)
            );
        Assert.Equal(2, mutationsByStep.Count);
        StorageInstanceMutationRequest confirmation = mutationsByStep[confirmStepId.ToString()];
        Assert.True(confirmation.AddCompleteConfirmation);
        Assert.Null(confirmation.DeleteInstance);
        StorageInstanceMutationRequest release = mutationsByStep[releaseStepId.ToString()];
        Assert.False(release.AddCompleteConfirmation);
        Assert.True(release.DeleteInstance?.Hard);
        Assert.Equal(ProcessStatus.Idle, release.ProcessState?.State?.Status);
    }

    [Fact]
    public async Task ExecuteCommand_WhenWorkflowOwnedSaveGetsStoragePreconditionFailed_ReturnsNonRetryableProblem()
    {
        await using ControllerSetup setup = CreateSetup(new AddBinaryDataCommand());
        setup.Services.Storage.SetStorageVersions(
            InstanceOwnerPartyId,
            setup.InstanceGuid,
            instanceVersion: 2,
            processStateVersion: 1
        );

        IActionResult result = await setup.Execute(AddBinaryDataCommand.Key, stepId: Guid.NewGuid());

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, objectResult.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(objectResult.Value);
        Assert.Equal("StoragePreconditionFailedException", problem.Title);
        Assert.Contains("stale", problem.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.True((bool)problem.Extensions["nonRetryable"]!);
        Assert.Single(GetMutationRequests(setup.Services));
    }

    [Fact]
    public async Task ExecuteCommand_WhenWorkflowOwnedSaveIsForbidden_DiagnosesIt_AndTheSameStepSavesAfterAPolicyFix()
    {
        await using ControllerSetup setup = CreateSetup(services =>
        {
            services.Services.AddSingleton<IWorkflowEngineCommand>(new AddBinaryDataCommand());
            services.Services.AddTelemetrySink();
        });
        setup.Services.Storage.ForbidMutations = true;
        Guid stepId = Guid.NewGuid();

        IActionResult denied = await setup.Execute(AddBinaryDataCommand.Key, stepId);

        var objectResult = Assert.IsType<ObjectResult>(denied);
        Assert.Equal(StatusCodes.Status500InternalServerError, objectResult.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(objectResult.Value);
        Assert.False(problem.Extensions.ContainsKey("nonRetryable"));
        AssertDenialReported(setup);
        // The denial is logged once, with Storage's exception.
        Assert.Single(setup.ServiceProvider.Logs, log => log.Exception is PlatformHttpException);

        setup.Services.Storage.ForbidMutations = false;

        IActionResult retried = await setup.Execute(AddBinaryDataCommand.Key, stepId);

        Assert.IsType<OkObjectResult>(retried);
        var (storedInstance, _) = setup.Services.Storage.GetInstanceAndData(InstanceOwnerPartyId, setup.InstanceGuid);
        Assert.Single(storedInstance.Data);
    }

    [Fact]
    public async Task ExecuteCommand_FlaggedRunOfACommandWhoseSaveIsCommitted_SucceedsWithoutRunningItAgain()
    {
        var command = new AddBinaryDataCommand();
        await using ControllerSetup setup = CreateSetup(
            command,
            (_, instance) => instance.Process!.Status = ProcessStatus.Processing
        );
        Guid stepId = Guid.NewGuid();
        await setup.Execute(AddBinaryDataCommand.Key, stepId);

        IActionResult flagged = await setup.Execute(AddBinaryDataCommand.Key, stepId, earlierAttemptUnsettled: true);

        var ok = Assert.IsType<OkObjectResult>(flagged);
        var response = Assert.IsType<AppCallbackResponse>(ok.Value);
        Assert.Equal(1, command.Executions);
        Assert.Single(setup.DeserializeState(response.State!).Instance.Data);
        var (storedInstance, _) = setup.Services.Storage.GetInstanceAndData(InstanceOwnerPartyId, setup.InstanceGuid);
        Assert.Single(storedInstance.Data);
    }

    // The request's token is what stops an attempt the engine has given up on from starting its save.
    [Fact]
    public async Task ExecuteCommand_WhenTheRequestIsAborted_DoesNotStartTheSave()
    {
        var command = new AddBinaryDataCommand();
        await using ControllerSetup setup = CreateSetup(command);
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            setup.Execute(AddBinaryDataCommand.Key, Guid.NewGuid(), cancellationToken: aborted.Token)
        );

        Assert.Equal(1, command.Executions);
        var (storedInstance, _) = setup.Services.Storage.GetInstanceAndData(InstanceOwnerPartyId, setup.InstanceGuid);
        Assert.Empty(storedInstance.Data);
    }

    [Fact]
    public async Task ExecuteCommand_WhenAFlaggedRequestIsAborted_DoesNotStartTheLookup()
    {
        var command = new TrackingNoOpCommand();
        await using ControllerSetup setup = CreateSetup(command);
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            setup.Execute(
                command.GetKey(),
                Guid.NewGuid(),
                earlierAttemptUnsettled: true,
                cancellationToken: aborted.Token
            )
        );

        Assert.False(command.Executed);
    }

    [Fact]
    public async Task ExecuteCommand_AuxiliaryEnqueueWithWrongPayload_FailsPermanently()
    {
        var client = new Mock<IWorkflowEngineClient>();
        await using ControllerSetup setup = CreateSetup(
            new EnqueueAuxiliaryWorkflows(client.Object, Mock.Of<IWorkflowCallbackTokenGenerator>())
        );

        IActionResult result = await setup.Execute(
            EnqueueAuxiliaryWorkflows.Key,
            Guid.NewGuid(),
            setup.CreateAcquirePayload()
        );

        var response = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, response.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(response.Value);
        Assert.Equal("InvalidPayloadException", problem.Title);
        Assert.Equal(true, problem.Extensions["nonRetryable"]);
        client.VerifyNoOtherCalls();
        Assert.Empty(setup.Services.Storage.RequestsResponses);
    }

    private sealed class CachedForm
    {
        public string? Status { get; set; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteCommand_CompletionEvent_WithStaleDerivedValue_EchoesStateWithoutStorage(bool retry)
    {
        var events = new Mock<IEventsClient>();
        await using ControllerSetup setup = CreateSetupWithStaleDerivedValue(
            services => services.AddSingleton<IWorkflowEngineCommand>(new CompletedAltinnEvent(events.Object)),
            new ProcessState { EndEvent = "EndEvent_1", Status = ProcessStatus.Idle }
        );

        IActionResult result = await setup.Execute(
            CompletedAltinnEvent.Key,
            Guid.NewGuid(),
            earlierAttemptUnsettled: retry
        );

        Assert.Single(events.Invocations);
        Assert.Empty(setup.Services.Storage.RequestsResponses);
        var response = Assert.IsType<AppCallbackResponse>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Equal(setup.State, response.State);
    }

    [Fact]
    public async Task ExecuteCommand_MintMailbox_AfterLostResponse_RecoversTheSameMailboxWithoutStorage()
    {
        var task = new ExternalStageTask();
        await using ControllerSetup setup = CreateSetupWithStaleDerivedValue(
            services =>
            {
                services.AddSingleton<IServiceTask>(task);
                services.AddSingleton<IWorkflowEngineClient, FakeWorkflowEngineClient>();
                services.AddSingleton<IWorkflowEngineCommand, MintMailbox>();
            },
            new ProcessState
            {
                Status = ProcessStatus.Processing,
                CurrentTask = new ProcessElementInfo { ElementId = "ServiceTask_1", AltinnTaskType = task.Type },
            }
        );
        Guid stepId = Guid.NewGuid();
        string? payload = CommandPayloadSerializer.Serialize(new MintMailboxPayload(task.Type, 0));

        async Task<WorkflowCallbackState> Mint(bool retry)
        {
            var result = await setup.Execute(MintMailbox.Key, stepId, payload, earlierAttemptUnsettled: retry);
            var response = Assert.IsType<AppCallbackResponse>(Assert.IsType<OkObjectResult>(result).Value);
            Assert.NotNull(response.State);
            return setup.DeserializeState(response.State);
        }

        WorkflowCallbackState first = await Mint(retry: false);
        WorkflowCallbackState retried = await Mint(retry: true);

        Assert.Empty(setup.Services.Storage.RequestsResponses);
        Assert.NotNull(new WorkflowCallbackStateCarry(first).FindMailbox(0));
        var original = setup.DeserializeState(setup.State);
        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(first with { Mailboxes = null }));
        Assert.Equal(JsonSerializer.Serialize(first), JsonSerializer.Serialize(retried));
    }

    private sealed class ExternalStageTask : IServiceTask
    {
        public string Type => "external";

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline) =>
            pipeline.ExternalStage(
                (_, _) => throw new NotSupportedException(),
                (_, _) => throw new NotSupportedException()
            );
    }

    private static ControllerSetup CreateSetupWithStaleDerivedValue(
        Action<IServiceCollection> configureServices,
        ProcessState process
    )
    {
        var form = new FormDataEntry
        {
            Id = Guid.NewGuid().ToString(),
            DataType = "form",
            Data = JsonSerializer.SerializeToElement(new CachedForm { Status = "completed" }),
        };
        return CreateSetup(
            services =>
            {
                configureServices(services.Services);
                services.AddDataType<CachedForm>(form.DataType, [ContentType]);
                services.AppMetadata.DataFields =
                [
                    new DataField
                    {
                        Id = "status",
                        DataTypeId = form.DataType,
                        Path = nameof(CachedForm.Status),
                    },
                ];
            },
            (_, instance) =>
            {
                instance.Process = process;
                instance.DataValues = new() { ["status"] = "draft" };
                instance.Data.Add(
                    new DataElement
                    {
                        Id = form.Id,
                        DataType = form.DataType,
                        ContentType = ContentType,
                    }
                );
            },
            formData: [form]
        );
    }

    [Fact]
    public async Task ExecuteCommand_FlaggedRunOfACommandThatSavesNothing_AfterTheInstanceMovedOn_Succeeds()
    {
        var command = new TrackingNoOpCommand();
        await using ControllerSetup setup = CreateSetup(command);
        setup.Services.Storage.SetStorageVersions(
            InstanceOwnerPartyId,
            setup.InstanceGuid,
            instanceVersion: 2,
            processStateVersion: 2
        );

        IActionResult result = await setup.Execute(command.GetKey(), Guid.NewGuid(), earlierAttemptUnsettled: true);

        Assert.IsType<OkObjectResult>(result);
        Assert.True(command.Executed);
    }

    [Fact]
    public async Task ExecuteCommand_WhenTheLookupOfAFlaggedRunIsForbidden_DiagnosesItAndFailsRetryably()
    {
        var command = new AddBinaryDataCommand();
        await using ControllerSetup setup = CreateSetup(services =>
        {
            services.Services.AddSingleton<IWorkflowEngineCommand>(command);
            services.Services.AddTelemetrySink();
        });
        setup.Services.Storage.ForbidMutations = true;

        IActionResult denied = await setup.Execute(
            AddBinaryDataCommand.Key,
            Guid.NewGuid(),
            earlierAttemptUnsettled: true
        );

        var objectResult = Assert.IsType<ObjectResult>(denied);
        Assert.Equal(StatusCodes.Status500InternalServerError, objectResult.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(objectResult.Value);
        Assert.False(problem.Extensions.ContainsKey("nonRetryable"));
        AssertDenialReported(setup);
        Assert.Equal(0, command.Executions);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task ExecuteCommand_WhenWorkflowOwnedSaveGetsAnotherStorageFailure_PropagatesWithoutTheDiagnosis(
        HttpStatusCode status
    )
    {
        await using ControllerSetup setup = CreateSetup(new AddBinaryDataCommand());
        setup.Services.Storage.ForcedMutationFailureMessage = "unrelated failure";
        setup.Services.Storage.ForcedMutationFailureStatus = status;

        await Assert.ThrowsAsync<PlatformHttpException>(() => setup.Execute(AddBinaryDataCommand.Key, Guid.NewGuid()));

        Assert.False(LoggedDenialDiagnosis(setup));
    }

    [Fact]
    public async Task ExecuteCommand_WhenCommandThrowsAWrappedForbidden_FailsRetryablyWithTheDiagnosis()
    {
        await using ControllerSetup setup = CreateSetup(services =>
        {
            services.Services.AddSingleton<IWorkflowEngineCommand>(new ThrowWrappedForbiddenCommand());
            services.Services.AddTelemetrySink();
        });

        IActionResult result = await setup.Execute(ThrowWrappedForbiddenCommand.Key, Guid.NewGuid());

        AssertRetryableFailure(result);
        Activity callback = AssertDenialReported(setup);
        OpenTelemetry.Logs.LogRecord denial = DenialLog(setup);
        var exception = Assert.IsType<InvalidOperationException>(denial.Exception);
        Assert.Contains(exception.Message, denial.FormattedMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(exception.Message, callback.StatusDescription, StringComparison.Ordinal);
        Assert.DoesNotContain(
            Assert.IsType<PlatformHttpException>(exception.InnerException).Message,
            callback.StatusDescription,
            StringComparison.Ordinal
        );
        Assert.Empty(GetMutationRequests(setup.Services));
    }

    [Fact]
    public async Task ExecuteCommand_WhenAcquireIsForbidden_FailsRetryablyWithTheDiagnosis()
    {
        await using ControllerSetup setup = CreateSetup(services => services.Services.AddTelemetrySink());
        setup.Services.Storage.ForbidMutations = true;

        IActionResult result = await setup.Execute(ProcessingStatusAcquirer.Key, stepId: Guid.NewGuid());

        AssertRetryableFailure(result);
        Activity callback = AssertDenialReported(setup);
        var exception = Assert.IsType<PlatformHttpException>(DenialLog(setup).Exception);
        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        Assert.DoesNotContain(exception.Message, callback.StatusDescription, StringComparison.Ordinal);
        var (storedInstance, _) = setup.Services.Storage.GetInstanceAndData(InstanceOwnerPartyId, setup.InstanceGuid);
        Assert.True(ProcessStatusHelper.IsIdle(storedInstance));
    }

    [Fact]
    public async Task ExecuteCommand_WhenInitialProcessAcquireGetsStaleInstanceVersion_FailsPermanentlyWithoutMutation()
    {
        await using ControllerSetup setup = CreateSetup(_ => { });
        setup.Services.Storage.SetStorageVersions(
            InstanceOwnerPartyId,
            setup.InstanceGuid,
            instanceVersion: 2,
            processStateVersion: 1
        );

        IActionResult result = await setup.Execute(ProcessingStatusAcquirer.Key, stepId: Guid.NewGuid());

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, objectResult.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(objectResult.Value);
        Assert.Equal("The instance changed before its initial process could claim it.", problem.Detail);
        Assert.True((bool)problem.Extensions["nonRetryable"]!);
        var (storedInstance, _) = setup.Services.Storage.GetInstanceAndData(InstanceOwnerPartyId, setup.InstanceGuid);
        Assert.True(ProcessStatusHelper.IsIdle(storedInstance));
        Assert.Single(GetMutationRequests(setup.Services));
    }

    [Fact]
    public async Task ExecuteCommand_WhenInitialProcessAcquireGetsProcessStatusConflict_FailsPermanentlyWithoutMutation()
    {
        await using ControllerSetup setup = CreateSetup(_ => { });
        var (storedInstance, _) = setup.Services.Storage.GetInstanceAndData(InstanceOwnerPartyId, setup.InstanceGuid);
        storedInstance.Process!.Status = ProcessStatus.Processing;
        setup.Services.Storage.EnforceExpectedProcessStatus = true;

        IActionResult result = await setup.Execute(ProcessingStatusAcquirer.Key, stepId: Guid.NewGuid());

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, objectResult.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(objectResult.Value);
        Assert.Equal(nameof(StorageProcessStatusConflictException), problem.Title);
        Assert.True((bool)problem.Extensions["nonRetryable"]!);
        Assert.Equal(ProcessStatus.Processing, storedInstance.Process.Status);
        StorageClientInterceptor.RequestResponse mutation = Assert.Single(GetMutationRequests(setup.Services));
        Assert.Equal("application/problem+json", mutation.ResponseContentHeaders.ContentType?.MediaType);
        using JsonDocument storageProblem = JsonDocument.Parse(mutation.ResponseBody);
        Assert.Equal(
            StorageProcessStatusConflictException.ErrorCode,
            storageProblem.RootElement.GetProperty("type").GetString()
        );
        Assert.Equal(StatusCodes.Status409Conflict, storageProblem.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("Process status conflict", storageProblem.RootElement.GetProperty("title").GetString());
        Assert.Contains(
            "Current status: 'processing'",
            storageProblem.RootElement.GetProperty("detail").GetString(),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ExecuteCommand_WhenAcquireGetsUnrelatedStorageConflict_PropagatesForTheEngineToRetry()
    {
        await using ControllerSetup setup = CreateSetup(_ => { });
        setup.Services.Storage.ForcedMutationFailureMessage = "unrelated conflict";

        PlatformHttpException exception = await Assert.ThrowsAsync<PlatformHttpException>(() =>
            setup.Execute(ProcessingStatusAcquirer.Key, stepId: Guid.NewGuid())
        );

        Assert.IsNotType<StorageProcessStatusConflictException>(exception);
        Assert.Equal(HttpStatusCode.Conflict, exception.Response.StatusCode);
        Assert.Contains("application/json", exception.Response.Headers["Content-Type"][0]);
        Assert.Equal("\"unrelated conflict\"", exception.Response.Content);
        var (storedInstance, _) = setup.Services.Storage.GetInstanceAndData(InstanceOwnerPartyId, setup.InstanceGuid);
        Assert.True(ProcessStatusHelper.IsIdle(storedInstance));
        Assert.Single(GetMutationRequests(setup.Services));
    }

    [Fact]
    public async Task ExecuteCommand_WhenAFileWasReplacedAndNothingIsCommitted_FailsPermanentlyAndSavesNothing()
    {
        var serviceTask = new LazyReadServiceTask(Guid.NewGuid());
        await using ControllerSetup setup = CreateLazyReadSetup(serviceTask, "captured"u8.ToArray());
        ReplaceTheFileInStorage(setup, serviceTask.DataElementId);

        IActionResult result = await setup.Execute(
            ExecuteServiceTask.Key,
            stepId: Guid.NewGuid(),
            LazyReadServiceTask.CommandPayload,
            collectionKey: "service-task-chain"
        );

        Assert.Contains(
            setup.ServiceProvider.Logs,
            log =>
                log.Exception is DataElementContentConflictException
                && log.FormattedMessage?.Contains("no_matching_save", StringComparison.Ordinal) == true
        );
        AssertStaleRead(result);
        var contentRequest = Assert.Single(
            setup.Services.Storage.RequestsResponses,
            request => request.RequestMethod == HttpMethod.Get && request.RequestUrl!.AbsolutePath.Contains("/data/")
        );
        Assert.Equal(
            StorageClientInterceptor.CreateDataETag(1),
            Assert.Single(contentRequest.RequestHeaders.IfMatch).ToString()
        );
        AssertTheOnlyMutationRequestIsALookup(setup);
    }

    public static TheoryData<string> ResultsAfterACaughtStaleRead => ["completed", "defer", "permanent failure"];

    [Theory]
    [MemberData(nameof(ResultsAfterACaughtStaleRead))]
    public async Task ExecuteCommand_WhenTheHandlerCatchesAStaleRead_SettlesItWhateverItReturns(string returned)
    {
        ServiceTaskResult afterTheCatch = returned switch
        {
            "completed" => ServiceTaskResult.Completed(),
            "defer" => ServiceTaskResult.Defer(TimeSpan.FromMinutes(1)),
            "permanent failure" => ServiceTaskResult.FailedPermanent("the file is not as expected"),
            _ => throw new ArgumentOutOfRangeException(nameof(returned), returned, null),
        };
        var serviceTask = new LazyReadServiceTask(Guid.NewGuid(), resultAfterAFailedRead: afterTheCatch);
        await using ControllerSetup setup = CreateLazyReadSetup(serviceTask, "captured"u8.ToArray());
        ReplaceTheFileInStorage(setup, serviceTask.DataElementId);

        IActionResult result = await setup.Execute(
            ExecuteServiceTask.Key,
            stepId: Guid.NewGuid(),
            LazyReadServiceTask.CommandPayload,
            collectionKey: "service-task-chain"
        );

        AssertStaleRead(result);
        AssertTheOnlyMutationRequestIsALookup(setup);
    }

    [Fact]
    public async Task ExecuteCommand_CaughtMissingFile_WithoutAMatchingSaveRetriesAndDiscardsTheDecision()
    {
        var task = new LazyReadServiceTask(Guid.NewGuid(), resultAfterAFailedRead: ServiceTaskResult.Completed());
        await using var setup = CreateLazyReadSetup(task, "captured"u8.ToArray());
        var (instance, _) = setup.Services.Storage.GetInstanceAndData(InstanceOwnerPartyId, setup.InstanceGuid);
        instance.Data.Clear();

        var result = await setup.Execute(ExecuteServiceTask.Key, Guid.NewGuid(), LazyReadServiceTask.CommandPayload);

        var error = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status500InternalServerError, error.StatusCode);
        Assert.False(Assert.IsType<ProblemDetails>(error.Value).Extensions.ContainsKey("nonRetryable"));
        AssertTheOnlyMutationRequestIsALookup(setup);
    }

    [Fact]
    public async Task ExecuteCommand_StepThatReplacedAFile_AnOverlappingRunGoesOnFromTheCommittedSave()
    {
        var serviceTask = new LazyReadServiceTask(Guid.NewGuid(), contentToSave: "rewritten"u8.ToArray());
        await using ControllerSetup setup = CreateLazyReadSetup(
            serviceTask,
            "captured"u8.ToArray(),
            services => services.Services.AddTelemetrySink()
        );
        Guid stepId = Guid.NewGuid();

        IActionResult committed = await setup.Execute(
            ExecuteServiceTask.Key,
            stepId,
            LazyReadServiceTask.CommandPayload,
            collectionKey: "service-task-chain"
        );
        IActionResult overlapping = await setup.Execute(
            ExecuteServiceTask.Key,
            stepId,
            LazyReadServiceTask.CommandPayload,
            collectionKey: "service-task-chain"
        );

        WorkflowCallbackState committedState = setup.DeserializeState(
            Assert.IsType<AppCallbackResponse>(Assert.IsType<OkObjectResult>(committed).Value).State!
        );
        WorkflowCallbackState followedState = setup.DeserializeState(
            Assert.IsType<AppCallbackResponse>(Assert.IsType<OkObjectResult>(overlapping).Value).State!
        );
        Assert.Equal(2, serviceTask.Runs);
        var spans = setup
            .ServiceProvider.GetRequiredService<TelemetrySink>()
            .CapturedActivities.Where(a => a.OperationName == "process.execute_service_task")
            .ToList();
        Assert.NotEmpty(spans);
        Assert.All(spans, a => Assert.Equal(ActivityStatusCode.Unset, a.Status));
        Assert.Equal(committedState.InstanceVersion, followedState.InstanceVersion);
        Assert.Equal(
            Assert.Single(committedState.Instance.Data).BlobVersionId,
            Assert.Single(followedState.Instance.Data).BlobVersionId
        );
        var (_, storedData) = setup.Services.Storage.GetInstanceAndData(InstanceOwnerPartyId, setup.InstanceGuid);
        Assert.Equal("rewritten"u8.ToArray(), storedData[serviceTask.DataElementId.ToString()]);
    }

    [Fact]
    public async Task ExecuteCommand_WhenTheLookupAfterAStaleReadIsForbidden_DiagnosesItAndFailsRetryably()
    {
        var serviceTask = new LazyReadServiceTask(Guid.NewGuid());
        await using ControllerSetup setup = CreateLazyReadSetup(
            serviceTask,
            "captured"u8.ToArray(),
            services => services.Services.AddTelemetrySink()
        );
        ReplaceTheFileInStorage(setup, serviceTask.DataElementId);
        setup.Services.Storage.ForbidMutations = true;

        IActionResult result = await setup.Execute(
            ExecuteServiceTask.Key,
            stepId: Guid.NewGuid(),
            LazyReadServiceTask.CommandPayload,
            collectionKey: "service-task-chain"
        );

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status500InternalServerError, objectResult.StatusCode);
        Assert.False(Assert.IsType<ProblemDetails>(objectResult.Value).Extensions.ContainsKey("nonRetryable"));
        AssertDenialReported(setup);
    }

    [Fact]
    public async Task ExecuteCommand_WhenStaleReadLookupThrows_LogsTheReadConflictAndPropagatesTheLookupFailure()
    {
        var task = new LazyReadServiceTask(Guid.NewGuid());
        await using ControllerSetup setup = CreateLazyReadSetup(task, "captured"u8.ToArray());
        ReplaceTheFileInStorage(setup, task.DataElementId);
        setup.Services.Storage.ForcedMutationFailureStatus = HttpStatusCode.ServiceUnavailable;
        setup.Services.Storage.ForcedMutationFailureMessage = "Storage unavailable";

        var failure = await Assert.ThrowsAsync<PlatformHttpException>(() =>
            setup.Execute(ExecuteServiceTask.Key, Guid.NewGuid(), LazyReadServiceTask.CommandPayload)
        );

        Assert.Equal(HttpStatusCode.ServiceUnavailable, failure.StatusCode);
        Assert.Contains(
            setup.ServiceProvider.Logs,
            log =>
                log.Exception is DataElementContentConflictException
                && log.FormattedMessage?.Contains("lookup_failed", StringComparison.Ordinal) == true
        );
    }

    private static void ReplaceTheFileInStorage(ControllerSetup setup, Guid dataElementId) =>
        setup.Services.Storage.AddDataRaw(
            dataElementId,
            "replaced"u8.ToArray(),
            StorageClientInterceptor.CreateBlobVersionId(2)
        );

    private static void AssertStaleRead(IActionResult result)
    {
        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, objectResult.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(objectResult.Value);
        Assert.Equal("Stale Read", problem.Title);
        Assert.Equal(true, problem.Extensions["nonRetryable"]);
    }

    private static void AssertTheOnlyMutationRequestIsALookup(ControllerSetup setup)
    {
        StorageInstanceMutationRequest lookup = DeserializeMutationRequest(
            Assert.Single(GetMutationRequests(setup.Services)).RequestBody!
        );
        Assert.Empty(lookup.CreateDataElements);
        Assert.Empty(lookup.UpdateDataElements);
        Assert.Empty(lookup.DeleteDataElements);
        Assert.Null(lookup.CallerResult);
    }

    private static ControllerSetup CreateLazyReadSetup(
        LazyReadServiceTask serviceTask,
        byte[] capturedContent,
        Action<MockedServiceCollection>? configureServices = null
    ) =>
        CreateSetup(
            services =>
            {
                configureServices?.Invoke(services);
                services.Services.AddSingleton<IServiceTask>(serviceTask);
                services.Services.AddSingleton<IWorkflowEngineCommand>(serviceProvider => new ExecuteServiceTask(
                    serviceProvider.GetRequiredService<AppImplementationFactory>(),
                    new MailboxDeliveryEnvelope(
                        serviceProvider.GetRequiredService<WorkflowStateSigner>(),
                        serviceProvider.GetRequiredService<WorkflowDataEncryptor>()
                    ),
                    serviceProvider.GetService<Telemetry>()
                ));
                services.Services.AddSingleton(Mock.Of<IProcessEngine>());
            },
            (services, instance) => AddFile(services, instance, serviceTask.DataElementId, capturedContent)
        );

    private static void AddFile(MockedServiceCollection services, Instance instance, Guid id, byte[] content)
    {
        string version = StorageClientInterceptor.CreateBlobVersionId(1);
        instance.Data.Add(
            new DataElement
            {
                Id = id.ToString(),
                InstanceGuid = GetInstanceGuid(instance).ToString(),
                DataType = DataTypeId,
                ContentType = ContentType,
                Filename = "task-data.json",
                BlobVersionId = version,
            }
        );
        services.Storage.AddDataRaw(id, content, version);
    }

    [Fact]
    public async Task ExecuteCommand_CaughtMissingFile_AnOverlappingNoOpReturnsTheCommittedDeletion()
    {
        await using var setup = CreateSetup(
            services =>
            {
                services.Services.AddSingleton<IOnTaskEndingHandler, OptionalFileCleanup>();
                services.Services.AddSingleton<IWorkflowEngineCommand, OnTaskEndingHook>();
            },
            (services, instance) => AddFile(services, instance, Guid.NewGuid(), "file"u8.ToArray())
        );
        Guid stepId = Guid.NewGuid();

        var committed = await Run();
        var overlapping = await Run();

        Assert.Empty(overlapping.Instance.Data);
        Assert.Equal(committed.InstanceVersion, overlapping.InstanceVersion);

        async Task<WorkflowCallbackState> Run()
        {
            var result = await setup.Execute(OnTaskEndingHook.Key, stepId);
            var response = Assert.IsType<AppCallbackResponse>(Assert.IsType<OkObjectResult>(result).Value);
            return setup.DeserializeState(response.State!);
        }
    }

    private sealed class OptionalFileCleanup : IOnTaskEndingHandler
    {
        public bool ShouldRunForTask(string taskId) => true;

        public async Task<HandlerResult> Execute(OnTaskEndingContext context)
        {
            var data = context.InstanceDataMutator;
            var file = data.Instance.Data.Single();
            try
            {
                await data.GetBinaryData(file);
            }
            catch (PlatformHttpException ex) when (ex.Response.StatusCode == HttpStatusCode.NotFound)
            {
                return HandlerResult.Success();
            }

            data.RemoveDataElement(file);
            return HandlerResult.Success();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteCommand_PaymentCleanup_AnOverlappingRunFollowsTheCommittedDeletion(bool abandon)
    {
        Guid paymentDataElementId = Guid.NewGuid();
        var paymentProcessor = new Mock<IPaymentProcessor>(MockBehavior.Strict);
        paymentProcessor.Setup(processor => processor.PaymentProcessorId).Returns("processor");
        paymentProcessor
            .Setup(processor =>
                processor.TerminatePayment(
                    It.IsAny<Instance>(),
                    It.IsAny<PaymentInformation>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true);
        var payment = new PaymentInformation
        {
            TaskId = "Task_1",
            Status = PaymentStatus.Created,
            OrderDetails = new OrderDetails
            {
                PaymentProcessorId = "processor",
                Currency = "NOK",
                OrderLines = [],
                Receiver = new PaymentReceiver(),
            },
            PaymentDetails = new PaymentDetails { PaymentId = "payment-1" },
        };
        await using ControllerSetup setup = CreateSetup(
            services =>
            {
                services.AddDataType(
                    new DataType
                    {
                        Id = "payment",
                        TaskIds = ["Task_1"],
                        AllowedContentTypes = [ContentType],
                        MaxCount = 1,
                    }
                );
                services
                    .Mock<IProcessReader>()
                    .Setup(reader => reader.GetAltinnTaskExtension("Task_1"))
                    .Returns(
                        new AltinnTaskExtension
                        {
                            PaymentConfiguration = new AltinnPaymentConfiguration
                            {
                                PaymentDataType = "payment",
                                PaymentReceiptPdfDataType = "receipt",
                            },
                        }
                    );
                services.Services.AddSingleton(paymentProcessor.Object);
                services.Services.AddSingleton<IProcessTask>(serviceProvider => new PaymentProcessTask(
                    Mock.Of<IPdfService>(),
                    serviceProvider.GetRequiredService<IProcessReader>(),
                    serviceProvider.GetRequiredService<AppImplementationFactory>()
                ));
                services.Services.AddSingleton<IWorkflowEngineCommand>(serviceProvider => new StartTask(
                    new ProcessTaskResolver(serviceProvider.GetRequiredService<AppImplementationFactory>())
                ));
                services.Services.AddSingleton<IWorkflowEngineCommand>(serviceProvider => new AbandonTask(
                    new ProcessTaskResolver(serviceProvider.GetRequiredService<AppImplementationFactory>())
                ));
            },
            (services, instance) =>
            {
                instance.Process = new ProcessState
                {
                    Status = ProcessStatus.Processing,
                    CurrentTask = new ProcessElementInfo
                    {
                        ElementId = "Task_1",
                        AltinnTaskType = AltinnTaskTypes.Payment,
                    },
                };
                instance.Data.Add(
                    new DataElement
                    {
                        Id = paymentDataElementId.ToString(),
                        InstanceGuid = GetInstanceGuid(instance).ToString(),
                        DataType = "payment",
                        ContentType = ContentType,
                        BlobVersionId = StorageClientInterceptor.CreateBlobVersionId(1),
                    }
                );
                services.Storage.AddDataRaw(
                    paymentDataElementId,
                    JsonSerializer.SerializeToUtf8Bytes(payment),
                    StorageClientInterceptor.CreateBlobVersionId(1)
                );
            }
        );
        string commandKey = abandon ? AbandonTask.Key : StartTask.Key;
        string commandPayload = CommandPayloadSerializer.Serialize(new ProcessTaskStagePayload(StageIndex: 0))!;
        Guid stepId = Guid.NewGuid();

        IActionResult committed = await setup.Execute(commandKey, stepId, commandPayload);
        IActionResult overlapping = await setup.Execute(commandKey, stepId, commandPayload);

        WorkflowCallbackState committedState = setup.DeserializeState(
            Assert.IsType<AppCallbackResponse>(Assert.IsType<OkObjectResult>(committed).Value).State!
        );
        WorkflowCallbackState followedState = setup.DeserializeState(
            Assert.IsType<AppCallbackResponse>(Assert.IsType<OkObjectResult>(overlapping).Value).State!
        );
        Assert.Empty(committedState.Instance.Data);
        Assert.Empty(followedState.Instance.Data);
        Assert.Equal(committedState.InstanceVersion, followedState.InstanceVersion);
        Assert.Equal(committedState.ProcessStateVersion, followedState.ProcessStateVersion);
        var (storedInstance, _) = setup.Services.Storage.GetInstanceAndData(InstanceOwnerPartyId, setup.InstanceGuid);
        Assert.Empty(storedInstance.Data);
        paymentProcessor.Verify(
            processor =>
                processor.TerminatePayment(
                    It.IsAny<Instance>(),
                    It.IsAny<PaymentInformation>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task ExecuteCommand_WhenCommandEndsProcess_ArchivesStoredAndCapturedState()
    {
        var ended = new DateTime(2026, 7, 10, 12, 34, 56, DateTimeKind.Utc);
        await using ControllerSetup setup = CreateSetup(new StageEndedProcessCommand(ended));

        IActionResult result = await setup.Execute(StageEndedProcessCommand.Key, stepId: Guid.NewGuid());

        var ok = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<AppCallbackResponse>(ok.Value);
        WorkflowCallbackState capturedState = setup.DeserializeState(response.State!);

        var (storedInstance, _) = setup.Services.Storage.GetInstanceAndData(InstanceOwnerPartyId, setup.InstanceGuid);
        Assert.True(storedInstance.Status.IsArchived);
        Assert.Equal(ended, storedInstance.Status.Archived);
        Assert.True(capturedState.Instance.Status.IsArchived);
        Assert.Equal(ended, capturedState.Instance.Status.Archived);
    }

    [Fact]
    public async Task ExecuteCommand_StepThatRunsNoServiceTask_SavesWithoutACallerResult()
    {
        await using ControllerSetup setup = CreateSetup(new StageEndedProcessCommand(DateTime.UtcNow));

        IActionResult result = await setup.Execute(StageEndedProcessCommand.Key, stepId: Guid.NewGuid());

        Assert.IsType<OkObjectResult>(result);
        string requestBody = Assert.Single(GetMutationRequests(setup.Services)).RequestBody!;
        Assert.DoesNotContain("callerResult", requestBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteCommand_AcquireProcessingStatus_PersistsAndRoundTripsThroughReplay()
    {
        await using ControllerSetup setup = CreateSetup(
            _ => { },
            (_, instance) => instance.Process!.Status = ProcessStatus.Idle
        );
        Guid stepId = Guid.NewGuid();

        IActionResult first = await setup.Execute(ProcessingStatusAcquirer.Key, stepId);
        IActionResult replay = await setup.Execute(ProcessingStatusAcquirer.Key, stepId);

        var firstState = setup.DeserializeState(
            Assert.IsType<AppCallbackResponse>(Assert.IsType<OkObjectResult>(first).Value).State!
        );
        var replayState = setup.DeserializeState(
            Assert.IsType<AppCallbackResponse>(Assert.IsType<OkObjectResult>(replay).Value).State!
        );
        List<StorageClientInterceptor.RequestResponse> requests = GetMutationRequests(setup.Services);
        Assert.Equal(2, requests.Count);
        foreach (StorageClientInterceptor.RequestResponse request in requests)
        {
            StorageInstanceMutationRequest mutation = NewtonsoftJson.DeserializeObject<StorageInstanceMutationRequest>(
                request.RequestBody!
            )!;
            Assert.Equal(ProcessStatus.Idle, mutation.ExpectedProcessStatus);
            Assert.Equal(ProcessStatus.Processing, mutation.ProcessState?.State?.Status);
            Assert.Equal("Task_1", mutation.ProcessState?.State?.CurrentTask?.ElementId);
            Assert.Empty(mutation.CreateDataElements);
            Assert.Empty(mutation.UpdateDataElements);
            Assert.Empty(mutation.DeleteDataElements);
            Assert.Null(mutation.DeleteInstance);
            Assert.Equal(
                stepId.ToString(),
                request.RequestHeaders.GetValues(StoragePreconditionHeaders.IdempotencyKeyHeaderName).Single()
            );
            Assert.Equal(
                "1",
                request.RequestHeaders.GetValues(StoragePreconditionHeaders.IfInstanceVersionMatchHeaderName).Single()
            );
            Assert.Equal(
                "1",
                request
                    .RequestHeaders.GetValues(StoragePreconditionHeaders.IfProcessStateVersionMatchHeaderName)
                    .Single()
            );
        }

        Assert.Equal(ProcessStatus.Processing, firstState.Instance.Process?.Status);
        Assert.Equal(ProcessStatus.Processing, replayState.Instance.Process?.Status);
        Assert.Equal(2, firstState.InstanceVersion);
        Assert.Equal(2, firstState.ProcessStateVersion);
        Assert.Equal(2, replayState.InstanceVersion);
        Assert.Equal(2, replayState.ProcessStateVersion);
        var (storedInstance, storedData) = setup.Services.Storage.GetInstanceAndData(
            InstanceOwnerPartyId,
            setup.InstanceGuid
        );
        Assert.Equal(ProcessStatus.Processing, storedInstance.Process?.Status);
        Assert.Equal("Task_1", storedInstance.Process?.CurrentTask?.ElementId);
        Assert.Empty(storedData);
    }

    [Fact]
    public async Task ExecuteCommand_ReleaseProcessingStatus_OnEndedProcess_CommitsReleaseAndHardDeleteAtomically()
    {
        var ended = new DateTime(2026, 7, 24, 8, 30, 0, DateTimeKind.Utc);
        await using ControllerSetup setup = CreateSetup(
            services =>
            {
                services.AppMetadata.AutoDeleteOnProcessEnd = true;
                services.Services.AddSingleton<IWorkflowEngineCommand>(serviceProvider => new ReleaseProcessingStatus(
                    serviceProvider.GetRequiredService<IAppFiles>()
                ));
            },
            (services, instance) =>
            {
                instance.Process = new ProcessState
                {
                    Status = ProcessStatus.Processing,
                    Ended = ended,
                    EndEvent = "EndEvent_1",
                };
            }
        );
        Guid stepId = Guid.NewGuid();

        IActionResult result = await setup.Execute(ReleaseProcessingStatus.Key, stepId);

        var response = Assert.IsType<AppCallbackResponse>(Assert.IsType<OkObjectResult>(result).Value);
        WorkflowCallbackState callbackState = setup.DeserializeState(response.State!);
        StorageClientInterceptor.RequestResponse request = Assert.Single(GetMutationRequests(setup.Services));
        StorageInstanceMutationRequest mutation = NewtonsoftJson.DeserializeObject<StorageInstanceMutationRequest>(
            request.RequestBody!
        )!;
        Assert.Equal(ProcessStatus.Processing, mutation.ExpectedProcessStatus);
        Assert.Equal(ProcessStatus.Idle, mutation.ProcessState?.State?.Status);
        Assert.Equal(ended, mutation.ProcessState?.State?.Ended);
        Assert.Equal("EndEvent_1", mutation.ProcessState?.State?.EndEvent);
        Assert.Null(mutation.ProcessState?.State?.CurrentTask);
        Assert.Empty(mutation.ProcessState!.Events!);
        Assert.Empty(mutation.DeleteDataElements);
        Assert.True(mutation.DeleteInstance?.Hard);
        Assert.Empty(mutation.CreateDataElements);
        Assert.Empty(mutation.UpdateDataElements);
        Assert.Empty(mutation.DataValues);
        Assert.Empty(mutation.PresentationTexts);
        Assert.Equal(
            stepId.ToString(),
            request.RequestHeaders.GetValues(StoragePreconditionHeaders.IdempotencyKeyHeaderName).Single()
        );
        Assert.Equal(
            "1",
            request.RequestHeaders.GetValues(StoragePreconditionHeaders.IfInstanceVersionMatchHeaderName).Single()
        );
        Assert.Equal(
            "1",
            request.RequestHeaders.GetValues(StoragePreconditionHeaders.IfProcessStateVersionMatchHeaderName).Single()
        );

        Assert.Equal(ProcessStatus.Idle, callbackState.Instance.Process?.Status);
        Assert.Equal(ended, callbackState.Instance.Process?.Ended);
        Assert.True(callbackState.Instance.Status.IsHardDeleted);
        Assert.Equal(2, callbackState.InstanceVersion);
        Assert.Equal(2, callbackState.ProcessStateVersion);
        var (storedInstance, storedData) = setup.Services.Storage.GetInstanceAndData(
            InstanceOwnerPartyId,
            setup.InstanceGuid
        );
        Assert.Equal(ProcessStatus.Idle, storedInstance.Process?.Status);
        Assert.Equal(ended, storedInstance.Process?.Ended);
        Assert.True(storedInstance.Status.IsHardDeleted);
        Assert.Empty(storedInstance.Data);
        Assert.Empty(storedData);
    }

    [Fact]
    public async Task ExecuteCommand_DeleteDataOnProcessEnd_DeletesDataAndKeepsProcessing()
    {
        Guid dataElementId = Guid.NewGuid();
        var ended = new DateTime(2026, 7, 24, 8, 30, 0, DateTimeKind.Utc);
        await using ControllerSetup setup = CreateSetup(
            services =>
            {
                DataType dataType = services.AppMetadata.DataTypes.Single(dataType => dataType.Id == DataTypeId);
                dataType.AppLogic = new ApplicationLogic { AutoDeleteOnProcessEnd = true };
                services.Services.AddSingleton<IWorkflowEngineCommand>(serviceProvider => new DeleteDataOnProcessEnd(
                    serviceProvider.GetRequiredService<IAppFiles>()
                ));
            },
            (services, instance) =>
            {
                instance.Process = new ProcessState
                {
                    Status = ProcessStatus.Processing,
                    Ended = ended,
                    EndEvent = "EndEvent_1",
                };
                instance.Data.Add(
                    new DataElement
                    {
                        Id = dataElementId.ToString(),
                        InstanceGuid = GetInstanceGuid(instance).ToString(),
                        DataType = DataTypeId,
                        ContentType = ContentType,
                        Filename = "data.json",
                        BlobVersionId = StorageClientInterceptor.CreateBlobVersionId(1),
                    }
                );
                services.Storage.AddDataRaw(
                    dataElementId,
                    """{"value":1}"""u8.ToArray(),
                    StorageClientInterceptor.CreateBlobVersionId(1)
                );
            }
        );
        Guid stepId = Guid.NewGuid();

        IActionResult result = await setup.Execute(DeleteDataOnProcessEnd.Key, stepId);

        var response = Assert.IsType<AppCallbackResponse>(Assert.IsType<OkObjectResult>(result).Value);
        WorkflowCallbackState callbackState = setup.DeserializeState(response.State!);
        StorageClientInterceptor.RequestResponse request = Assert.Single(GetMutationRequests(setup.Services));
        StorageInstanceMutationRequest mutation = NewtonsoftJson.DeserializeObject<StorageInstanceMutationRequest>(
            request.RequestBody!
        )!;
        Assert.Equal(ProcessStatus.Processing, mutation.ExpectedProcessStatus);
        Assert.Null(mutation.ProcessState);
        var delete = Assert.Single(mutation.DeleteDataElements);
        Assert.Equal(dataElementId, delete.DataElementId);
        Assert.Null(mutation.DeleteInstance);
        Assert.Empty(mutation.CreateDataElements);
        Assert.Empty(mutation.UpdateDataElements);
        Assert.Empty(mutation.DataValues);
        Assert.Empty(mutation.PresentationTexts);
        Assert.Equal(
            stepId.ToString(),
            request.RequestHeaders.GetValues(StoragePreconditionHeaders.IdempotencyKeyHeaderName).Single()
        );
        Assert.Equal(
            "1",
            request.RequestHeaders.GetValues(StoragePreconditionHeaders.IfInstanceVersionMatchHeaderName).Single()
        );
        Assert.Equal(
            "1",
            request.RequestHeaders.GetValues(StoragePreconditionHeaders.IfProcessStateVersionMatchHeaderName).Single()
        );

        Assert.Equal(ProcessStatus.Processing, callbackState.Instance.Process?.Status);
        Assert.False(callbackState.Instance.Status?.IsHardDeleted == true);
        Assert.Empty(callbackState.Instance.Data);
        Assert.Equal(2, callbackState.InstanceVersion);
        // A save without process state leaves the process state version alone.
        Assert.Equal(1, callbackState.ProcessStateVersion);
        var (storedInstance, storedData) = setup.Services.Storage.GetInstanceAndData(
            InstanceOwnerPartyId,
            setup.InstanceGuid
        );
        Assert.Equal(ProcessStatus.Processing, storedInstance.Process?.Status);
        Assert.False(storedInstance.Status?.IsHardDeleted == true);
        Assert.Empty(storedInstance.Data);
        Assert.Empty(storedData);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteCommand_WhenDurableServiceTaskFails_LeavesProcessingOwnedAndDoesNotSave(bool permanent)
    {
        await using ControllerSetup setup = CreateFailingServiceTaskSetup(new FailingServiceTask(permanent));
        string payload = CommandPayloadSerializer.Serialize(
            new ExecuteServiceTaskPayload(FailingServiceTask.ServiceTaskType, ItemIndex: 0)
        )!;

        IActionResult result = await setup.Execute(ExecuteServiceTask.Key, Guid.NewGuid(), payload);

        var error = Assert.IsType<ObjectResult>(result);
        Assert.Equal(
            permanent ? StatusCodes.Status422UnprocessableEntity : StatusCodes.Status500InternalServerError,
            error.StatusCode
        );
        Assert.Contains(
            FailingServiceTask.Failure,
            Assert.IsType<ProblemDetails>(error.Value).Detail,
            StringComparison.Ordinal
        );
        var callback = CallbackActivity(setup);
        Assert.Equal(ActivityStatusCode.Error, callback.Status);
        Assert.Equal("workflow_command_failed", callback.GetTagItem("error.type"));
        Assert.Empty(callback.Events);
        Assert.DoesNotContain(FailingServiceTask.Failure, callback.StatusDescription, StringComparison.Ordinal);
        // Logged once: as an error when no retry can fix it, and as a warning when the engine runs it again. The
        // task need not log the exception it returns.
        var failure = Assert.Single(setup.ServiceProvider.Logs, log => log.LogLevel >= LogLevel.Warning);
        Assert.Equal(permanent ? LogLevel.Error : LogLevel.Warning, failure.LogLevel);
        Assert.Same(permanent ? FailingServiceTask.Cause : null, failure.Exception);
        Assert.Equal(callback.TraceId, failure.TraceId);
        Assert.Equal(callback.SpanId, failure.SpanId);
        Assert.Contains(FailingServiceTask.Failure, failure.FormattedMessage, StringComparison.Ordinal);
        Assert.Empty(GetMutationRequests(setup.Services));
        var (storedInstance, _) = setup.Services.Storage.GetInstanceAndData(InstanceOwnerPartyId, setup.InstanceGuid);
        Assert.Equal(ProcessStatus.Processing, storedInstance.Process?.Status);
        Assert.Equal("ServiceTask_1", storedInstance.Process?.CurrentTask?.ElementId);
        Assert.Equal(FailingServiceTask.ServiceTaskType, storedInstance.Process?.CurrentTask?.AltinnTaskType);
    }

    // The task has decided what its failure means. A 403 can come from a service the task calls, such as the eFormidling
    // gateway, so the app's policy isn't blamed, and a conflict the task gave up on isn't answered as one to retry.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteCommand_WhenAServiceTaskReturnsAFailureWithItsCause_KeepsTheTasksDecision(bool conflict)
    {
        Exception cause = conflict
            ? new DataElementContentConflictException("1337/instance", Guid.NewGuid(), new IOException())
            : new PlatformHttpException(HttpStatusCode.Forbidden, "The gateway refused the request");
        await using ControllerSetup setup = CreateFailingServiceTaskSetup(
            new FailingServiceTask(permanent: true, cause)
        );
        string payload = CommandPayloadSerializer.Serialize(
            new ExecuteServiceTaskPayload(FailingServiceTask.ServiceTaskType, ItemIndex: 0)
        )!;

        IActionResult result = await setup.Execute(ExecuteServiceTask.Key, Guid.NewGuid(), payload);

        Assert.Equal(StatusCodes.Status422UnprocessableEntity, Assert.IsType<ObjectResult>(result).StatusCode);
        Activity callback = CallbackActivity(setup);
        Assert.Equal("workflow_command_failed", callback.GetTagItem("error.type"));
        Assert.Null(callback.GetTagItem(Telemetry.InternalLabels.ServiceOwnerAuthorizationDenied));
        var failure = Assert.Single(setup.ServiceProvider.Logs, log => log.LogLevel >= LogLevel.Warning);
        Assert.Same(cause, failure.Exception);
        Assert.Contains(FailingServiceTask.Failure, failure.FormattedMessage, StringComparison.Ordinal);
        Assert.False(LoggedDenialDiagnosis(setup));
    }

    private static ControllerSetup CreateFailingServiceTaskSetup(FailingServiceTask task) =>
        CreateSetup(
            services =>
            {
                services.Services.AddTelemetrySink();
                services.Services.AddSingleton<IServiceTask>(task);
                services.Services.AddSingleton<IWorkflowEngineCommand>(serviceProvider => new ExecuteServiceTask(
                    serviceProvider.GetRequiredService<AppImplementationFactory>(),
                    new MailboxDeliveryEnvelope(
                        serviceProvider.GetRequiredService<WorkflowStateSigner>(),
                        serviceProvider.GetRequiredService<WorkflowDataEncryptor>()
                    )
                ));
            },
            (_, instance) =>
            {
                instance.Process!.Status = ProcessStatus.Processing;
                instance.Process.CurrentTask = new ProcessElementInfo
                {
                    ElementId = "ServiceTask_1",
                    AltinnTaskType = FailingServiceTask.ServiceTaskType,
                };
            }
        );

    [Fact]
    public Task ExecuteCommand_ServiceTaskDefersAfterAddingADataElement_ReturnsNonRetryableProblem() =>
        AssertDeferralAfterStagingReturnsNonRetryableProblem(mutator =>
            mutator.AddBinaryDataElement(DataTypeId, ContentType, "added.json", "{}"u8.ToArray())
        );

    [Fact]
    public Task ExecuteCommand_ServiceTaskDefersAfterSettingADataValue_ReturnsNonRetryableProblem() =>
        AssertDeferralAfterStagingReturnsNonRetryableProblem(mutator =>
            (mutator.Instance.DataValues ??= [])["status"] = "sent"
        );

    [Fact]
    public Task ExecuteCommand_ServiceTaskDefersAfterSettingAPresentationText_ReturnsNonRetryableProblem() =>
        AssertDeferralAfterStagingReturnsNonRetryableProblem(mutator =>
            (mutator.Instance.PresentationTexts ??= [])["status"] = "Sent"
        );

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ExecuteCommand_ServiceTaskSetsADerivedDataValue_ReturnsNonRetryableProblem(bool defer) =>
        AssertServiceTaskReturnsNonRetryableProblem(
            mutator => (mutator.Instance.DataValues ??= [])["derived"] = "set",
            defer,
            "Instance Change Not Savable"
        );

    private static Task AssertDeferralAfterStagingReturnsNonRetryableProblem(
        Action<IInstanceDataMutator> stageChange
    ) => AssertServiceTaskReturnsNonRetryableProblem(stageChange, defer: true, "Deferral With Data Changes");

    private static async Task AssertServiceTaskReturnsNonRetryableProblem(
        Action<IInstanceDataMutator> stageChange,
        bool defer,
        string expectedTitle
    )
    {
        await using ControllerSetup setup = CreateSetup(
            services =>
            {
                services.AppMetadata.DataFields =
                [
                    new DataField
                    {
                        Id = "derived",
                        DataTypeId = DataTypeId,
                        Path = "status",
                    },
                ];
                services.Services.AddSingleton<IServiceTask>(new ChangingServiceTask(stageChange, defer));
                services.Services.AddSingleton<IWorkflowEngineCommand>(serviceProvider => new ExecuteServiceTask(
                    serviceProvider.GetRequiredService<AppImplementationFactory>(),
                    new MailboxDeliveryEnvelope(
                        serviceProvider.GetRequiredService<WorkflowStateSigner>(),
                        serviceProvider.GetRequiredService<WorkflowDataEncryptor>()
                    )
                ));
            },
            (_, instance) =>
            {
                instance.Process!.Status = ProcessStatus.Processing;
                instance.Process.CurrentTask = new ProcessElementInfo
                {
                    ElementId = "ServiceTask_1",
                    AltinnTaskType = ChangingServiceTask.ServiceTaskType,
                };
            }
        );
        string payload = CommandPayloadSerializer.Serialize(
            new ExecuteServiceTaskPayload(ChangingServiceTask.ServiceTaskType, ItemIndex: 0)
        )!;

        IActionResult result = await setup.Execute(ExecuteServiceTask.Key, Guid.NewGuid(), payload);

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, objectResult.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(objectResult.Value);
        Assert.Equal(expectedTitle, problem.Title);
        Assert.Equal(true, problem.Extensions["nonRetryable"]);
        Assert.Empty(GetMutationRequests(setup.Services));
    }

    private static ControllerSetup CreateSetup(IWorkflowEngineCommand command) =>
        CreateSetup(services => services.Services.AddSingleton<IWorkflowEngineCommand>(command));

    private static ControllerSetup CreateSetup(
        IWorkflowEngineCommand command,
        Action<MockedServiceCollection, Instance> configureInstance
    ) => CreateSetup(services => services.Services.AddSingleton<IWorkflowEngineCommand>(command), configureInstance);

    private static ControllerSetup CreateSetup(
        Action<MockedServiceCollection> configureServices,
        Action<MockedServiceCollection, Instance>? configureInstance = null,
        List<FormDataEntry>? formData = null,
        Func<WorkflowStateSigner, Instance, string>? createState = null
    )
    {
        var services = new MockedServiceCollection();
        services.AddDataType(
            new DataType
            {
                Id = DataTypeId,
                TaskIds = ["Task_1"],
                AllowedContentTypes = [ContentType],
                MaxCount = 10,
            }
        );
        // Callback state capture reads the process for the signee-state data types it carries.
        services.Mock<IProcessReader>().Setup(reader => reader.GetProcessTasks()).Returns([]);
        configureServices(services);
        services.Mock<IWorkflowEngineService>();
        services.Services.AddSingleton<WorkflowCallbackStateService>();
        services.Services.AddTransient<ProcessingStatusAcquirer>();
        services.Services.AddTransient<WorkflowStateSigner>();
        services.Services.AddSingleton<WorkflowDataEncryptor>();
        var stateSigningCode = new AppCode
        {
            Id = "test-secret-id",
            Code = "test-state-signing-secret-long-enough",
            IssuedAt = DateTimeOffset.UtcNow.AddDays(-1),
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(186),
        };
        var secretProviderMock = new Mock<IWorkflowCallbackSecretProvider>(MockBehavior.Strict);
        secretProviderMock.Setup(p => p.GetSigningSecret()).Returns(stateSigningCode);
        secretProviderMock.Setup(p => p.GetValidationSecrets()).Returns([stateSigningCode]);
        services.Services.AddSingleton(secretProviderMock.Object);

        Guid instanceGuid = Guid.NewGuid();
        var instance = new Instance
        {
            Id = $"{InstanceOwnerPartyId}/{instanceGuid}",
            AppId = $"{MockedServiceCollection.Org}/{MockedServiceCollection.App}",
            Org = MockedServiceCollection.Org,
            InstanceOwner = new InstanceOwner { PartyId = InstanceOwnerPartyId.ToString() },
            Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = "Task_1" } },
            Data = [],
        };
        configureInstance?.Invoke(services, instance);
        services.Storage.AddInstance(instance);
        services.Storage.SetStorageVersions(
            InstanceOwnerPartyId,
            instanceGuid,
            instanceVersion: 1,
            processStateVersion: 1
        );

        WrappedServiceProvider serviceProvider = services.BuildServiceProvider();
        var controller = new WorkflowEngineCallbackController(
            serviceProvider,
            serviceProvider.GetRequiredService<ILogger<WorkflowEngineCallbackController>>(),
            serviceProvider.GetService<Telemetry>()
        );

        WorkflowStateSigner stateSigner = serviceProvider.GetRequiredService<WorkflowStateSigner>();
        // Indent the JSON so capturing the state again would change its bytes.
        string state =
            createState?.Invoke(stateSigner, instance)
            ?? stateSigner.Sign(
                JsonSerializer.Serialize(
                    new WorkflowCallbackState
                    {
                        Instance = instance,
                        InstanceVersion = 1,
                        ProcessStateVersion = 1,
                        FormData = formData ?? [],
                    },
                    new JsonSerializerOptions { WriteIndented = true }
                ),
                SigningDomain.CallbackState
            );

        return new ControllerSetup(services, serviceProvider, controller, instanceGuid, state);
    }

    private static Guid GetInstanceGuid(Instance instance) => Guid.Parse(instance.Id!.Split('/')[1]);

    private static Activity CallbackActivity(ControllerSetup setup) =>
        Assert.Single(
            setup.ServiceProvider.GetRequiredService<TelemetrySink>().CapturedActivities,
            activity => activity.OperationName == "process.callback"
        );

    private static Activity AssertDenialReported(ControllerSetup setup)
    {
        Assert.True(LoggedDenialDiagnosis(setup));
        Activity callback = CallbackActivity(setup);
        Assert.Single(
            setup.ServiceProvider.Logs,
            log => log.SpanId == callback.SpanId && log.LogLevel == LogLevel.Error
        );
        Assert.Equal(true, callback.GetTagItem(Telemetry.InternalLabels.ServiceOwnerAuthorizationDenied));
        Assert.Equal("service_owner_authorization_denied", callback.GetTagItem("error.type"));
        Assert.Equal(ActivityStatusCode.Error, callback.Status);
        return callback;
    }

    private static void AssertRetryableFailure(IActionResult result)
    {
        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status500InternalServerError, objectResult.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(objectResult.Value);
        Assert.False(problem.Extensions.ContainsKey("nonRetryable"));
    }

    private static OpenTelemetry.Logs.LogRecord DenialLog(ControllerSetup setup)
    {
        string diagnosis = ServiceOwnerAuthorizationDiagnostics.Describe(
            TestApplicationMetadata.ToImmutable(setup.Services.AppMetadata)
        );
        return Assert.Single(
            setup.ServiceProvider.Logs,
            log =>
                log.LogLevel == LogLevel.Error
                && log.FormattedMessage?.Contains(diagnosis, StringComparison.Ordinal) == true
        );
    }

    private static bool LoggedDenialDiagnosis(ControllerSetup setup)
    {
        string diagnosis = ServiceOwnerAuthorizationDiagnostics.Describe(
            TestApplicationMetadata.ToImmutable(setup.Services.AppMetadata)
        );
        return setup.ServiceProvider.Logs.Exists(log =>
            log.LogLevel == LogLevel.Error
            && log.FormattedMessage?.Contains(diagnosis, StringComparison.Ordinal) == true
        );
    }

    private static List<Altinn.App.Tests.Common.Mocks.StorageClientInterceptor.RequestResponse> GetMutationRequests(
        MockedServiceCollection services
    ) =>
        services
            .Storage.RequestsResponses.Where(request =>
                request.RequestMethod == HttpMethod.Post
                && request.RequestUrl?.AbsolutePath.EndsWith("/mutations", StringComparison.Ordinal) == true
            )
            .ToList();

    private static StorageInstanceMutationRequest DeserializeMutationRequest(string requestBody)
    {
        if (requestBody.StartsWith('{'))
        {
            return NewtonsoftJson.DeserializeObject<StorageInstanceMutationRequest>(requestBody)!;
        }

        const string jsonPartStart = "\r\n\r\n{";
        int partStart = requestBody.IndexOf(jsonPartStart, StringComparison.Ordinal);
        int start = partStart < 0 ? -1 : partStart + jsonPartStart.Length - 1;
        Assert.True(start >= 0, "Mutation JSON part was not found in the multipart request body.");
        int end = requestBody.IndexOf("\r\n--", start, StringComparison.Ordinal);
        Assert.True(end > start, "Mutation JSON part was not terminated by a multipart boundary.");
        return NewtonsoftJson.DeserializeObject<StorageInstanceMutationRequest>(requestBody[start..end])!;
    }

    private sealed class PayloadCommand : UnitOfWorkCommandBase<ProcessTaskStagePayload>
    {
        public const string Key = "PayloadForCallbackTest";

        public bool Executed { get; private set; }

        public override string GetKey() => Key;

        public override Task<WorkflowEngineCommandResult> Execute(
            UnitOfWorkCommandContext context,
            ProcessTaskStagePayload payload
        )
        {
            Executed = true;
            return Task.FromResult<WorkflowEngineCommandResult>(new SuccessfulWorkflowEngineCommandResult());
        }
    }

    private sealed class TrackingNoOpCommand : IUnitOfWorkCommand
    {
        public bool Executed { get; private set; }

        public string? Language { get; private set; }

        public string GetKey() => "NoOpForCallbackTest";

        public Task<WorkflowEngineCommandResult> Execute(UnitOfWorkCommandContext context)
        {
            Executed = true;
            Language = context.InstanceDataMutator.Language;
            return Task.FromResult<WorkflowEngineCommandResult>(new SuccessfulWorkflowEngineCommandResult());
        }
    }

    // Like app code a command runs without catching, such as IInstantiationProcessor.DataCreation.
    private sealed class ThrowWrappedForbiddenCommand : IUnitOfWorkCommand
    {
        public const string Key = "ThrowWrappedForbiddenForCallbackTest";

        public string GetKey() => Key;

        public Task<WorkflowEngineCommandResult> Execute(UnitOfWorkCommandContext context) =>
            throw new InvalidOperationException(
                "Data creation failed",
                new PlatformHttpException(HttpStatusCode.Forbidden, "Storage refused the request")
            );
    }

    private sealed class AddBinaryDataCommand : IUnitOfWorkCommand
    {
        public const string Key = "AddBinaryDataForCallbackTest";

        public int Executions { get; private set; }

        public string GetKey() => Key;

        public Task<WorkflowEngineCommandResult> Execute(UnitOfWorkCommandContext context)
        {
            Executions++;
            context.InstanceDataMutator.AddBinaryDataElement(
                DataTypeId,
                ContentType,
                "created.json",
                Encoding.UTF8.GetBytes("""{"status":"created"}""")
            );
            return Task.FromResult<WorkflowEngineCommandResult>(new SuccessfulWorkflowEngineCommandResult());
        }
    }

    private sealed class LazyReadServiceTask(
        Guid dataElementId,
        byte[]? contentToSave = null,
        ServiceTaskResult? resultAfterAFailedRead = null
    ) : IServiceTask
    {
        public const string ServiceTaskType = "LazyReadForCallbackTest";

        public static string CommandPayload =>
            CommandPayloadSerializer.Serialize(new ExecuteServiceTaskPayload(ServiceTaskType, ItemIndex: 0))!;

        public Guid DataElementId => dataElementId;

        public int Runs { get; private set; }

        public string Type => ServiceTaskType;

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline) => pipeline.Stage(Execute);

        public async Task<ServiceTaskResult> Execute(StageContext context)
        {
            Runs++;
            try
            {
                await context.InstanceDataMutator.GetBinaryData(new DataElementIdentifier(dataElementId));
            }
            catch (Exception) when (resultAfterAFailedRead is not null)
            {
                return resultAfterAFailedRead;
            }

            if (contentToSave is not null)
            {
                context.InstanceDataMutator.UpdateBinaryDataElement(
                    new DataElementIdentifier(dataElementId),
                    ContentType,
                    contentToSave
                );
            }
            return ServiceTaskResult.Completed();
        }
    }

    private sealed class CapturingServiceTask(bool stageMutation) : IServiceTask
    {
        public const string ServiceTaskType = "CaptureWorkflowMetadataForCallbackTest";

        public string Type => ServiceTaskType;

        public StageContext? ReceivedContext { get; private set; }

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline) => pipeline.Stage(Execute);

        public Task<ServiceTaskResult> Execute(StageContext context)
        {
            ReceivedContext = context;
            if (stageMutation)
            {
                context.InstanceDataMutator.AddBinaryDataElement(
                    DataTypeId,
                    ContentType,
                    "metadata.json",
                    "{}"u8.ToArray()
                );
            }

            return Task.FromResult(ServiceTaskResult.Completed());
        }
    }

    private sealed class SuccessfulServiceTask(string action) : IServiceTask
    {
        public const string ServiceTaskType = "SuccessfulTaskForCallbackTest";

        public string Type => ServiceTaskType;

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline) => pipeline.Stage(Execute);

        public Task<ServiceTaskResult> Execute(StageContext context)
        {
            context.InstanceDataMutator.AddBinaryDataElement(
                DataTypeId,
                ContentType,
                "service-task-output.json",
                "{}"u8.ToArray()
            );
            return Task.FromResult(ServiceTaskResult.EndTask(action));
        }
    }

    private sealed class ChangingServiceTask(Action<IInstanceDataMutator> stageChange, bool defer) : IServiceTask
    {
        public const string ServiceTaskType = "ChangeForCallbackTest";

        public string Type => ServiceTaskType;

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline) => pipeline.Stage(Execute);

        public Task<ServiceTaskResult> Execute(StageContext context)
        {
            stageChange(context.InstanceDataMutator);
            return Task.FromResult(
                defer ? ServiceTaskResult.Defer(TimeSpan.FromMinutes(1)) : ServiceTaskResult.Completed()
            );
        }
    }

    private sealed class FailingServiceTask(bool permanent = false, Exception? cause = null) : IServiceTask
    {
        public const string ServiceTaskType = "FailDurableServiceTaskForCallbackTest";
        public const string Failure = "Expected failure";
        public static readonly InvalidOperationException Cause = new("The cause of the expected failure");

        public string Type => ServiceTaskType;

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline) => pipeline.Stage(Execute);

        public Task<ServiceTaskResult> Execute(StageContext context) =>
            Task.FromResult(
                permanent
                    ? ServiceTaskResult.FailedPermanent(Failure, cause ?? Cause)
                    : ServiceTaskResult.FailedRetryable(Failure)
            );
    }

    private sealed class StageEndedProcessCommand(DateTime ended) : IUnitOfWorkCommand
    {
        public const string Key = "StageEndedProcessForCallbackTest";

        public string GetKey() => Key;

        public Task<WorkflowEngineCommandResult> Execute(UnitOfWorkCommandContext context)
        {
            var unitOfWork = Assert.IsType<InstanceDataUnitOfWork>(context.InstanceDataMutator);
            var endedProcessState = new ProcessState { Ended = ended, EndEvent = "EndEvent_1" };
            var processStateChange = new ProcessStateChange
            {
                OldProcessState = unitOfWork.Instance.Process,
                NewProcessState = endedProcessState,
                Events = [],
            };
            unitOfWork.Instance.Process = endedProcessState;
            unitOfWork.UpdateProcessState(processStateChange);
            return Task.FromResult<WorkflowEngineCommandResult>(new SuccessfulWorkflowEngineCommandResult());
        }
    }

    private sealed class CallbackClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan elapsed) => now += elapsed;
    }

    private sealed record ControllerSetup(
        MockedServiceCollection Services,
        WrappedServiceProvider ServiceProvider,
        WorkflowEngineCallbackController Controller,
        Guid InstanceGuid,
        string State
    ) : IAsyncDisposable
    {
        public Guid WorkflowId { get; } = Guid.NewGuid();

        public string CreateAcquirePayload()
        {
            ProcessState source = Assert.IsType<ProcessState>(DeserializeState(State).Instance.Process);
            var target = new ProcessState
            {
                CurrentTask = new ProcessElementInfo
                {
                    ElementId = "Task_2",
                    AltinnTaskType = "data",
                    Flow = 1,
                },
            };
            var change = new ProcessStateChange
            {
                OldProcessState = source,
                NewProcessState = target,
                Events =
                [
                    new() { EventType = InstanceEventType.process_EndTask.ToString(), ProcessInfo = source },
                    new() { EventType = InstanceEventType.process_StartTask.ToString(), ProcessInfo = target },
                ],
            };

            return CommandPayloadSerializer.Serialize(new AcquireProcessingStatusPayload(change))
                ?? throw new InvalidOperationException("Failed to serialize the acquire payload.");
        }

        private static readonly DateTimeOffset FixtureExecutionReferenceTime = new(
            2025,
            3,
            14,
            9,
            26,
            53,
            TimeSpan.Zero
        );

        public Task<IActionResult> Execute(
            string commandKey,
            Guid stepId,
            string? commandPayload = null,
            string? collectionKey = null,
            Actor? actor = null,
            bool isFinalWaitCheck = false,
            int deferCount = 0,
            bool earlierAttemptUnsettled = false,
            CancellationToken cancellationToken = default
        ) =>
            Execute(
                commandKey,
                stepId,
                commandPayload,
                FixtureExecutionReferenceTime,
                collectionKey,
                actor,
                isFinalWaitCheck,
                deferCount,
                earlierAttemptUnsettled,
                cancellationToken
            );

        public async Task<IActionResult> Execute(
            string commandKey,
            Guid stepId,
            string? commandPayload,
            DateTimeOffset executionReferenceTime,
            string? collectionKey = null,
            Actor? actor = null,
            bool isFinalWaitCheck = false,
            int deferCount = 0,
            bool earlierAttemptUnsettled = false,
            CancellationToken cancellationToken = default
        )
        {
            Controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
            if (collectionKey is not null)
            {
                Controller.HttpContext.Request.Headers["Collection-Key"] = collectionKey;
            }

            var payload = new AppCallbackPayload
            {
                CommandKey = commandKey,
                Payload = commandPayload,
                WorkflowId = WorkflowId,
                StepId = stepId,
                ExecutionReferenceTime = executionReferenceTime,
                State = State,
                IsFinalWaitCheck = isFinalWaitCheck,
                DeferCount = deferCount,
                EarlierAttemptUnsettled = earlierAttemptUnsettled,
            };
            // What the callback scheme would authenticate for a token minted for this actor.
            Controller.HttpContext.User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    [
                        new Claim(
                            JwtClaimTypes.WorkflowCallback.Actor,
                            WorkflowCallbackActorClaim.Serialize(actor ?? DefaultActor)
                        ),
                    ],
                    WorkflowEngineCallbackDefaults.AuthenticationScheme
                )
            );

            return await Controller.ExecuteCommand(
                MockedServiceCollection.Org,
                MockedServiceCollection.App,
                InstanceOwnerPartyId,
                InstanceGuid,
                commandKey,
                payload,
                cancellationToken
            );
        }

        public WorkflowCallbackState DeserializeState(string signedState) =>
            JsonSerializer.Deserialize<WorkflowCallbackState>(
                ServiceProvider
                    .GetRequiredService<WorkflowStateSigner>()
                    .Verify(signedState, SigningDomain.CallbackState)
            ) ?? throw new InvalidOperationException("Failed to deserialize callback state.");

        public async ValueTask DisposeAsync() => await ServiceProvider.DisposeAsync();
    }
}
