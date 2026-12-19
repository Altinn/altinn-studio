using System.Globalization;
using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Features.Notifications;
using Altinn.App.Core.Features.Notifications.Future;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Process.ProcessTasks;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.AltinnEvents;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.ProcessEnd;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskAbandon;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskEnd;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskStart;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Notifications.Future;
using Altinn.App.Core.Models.Process;
using Altinn.App.Tests.Common.Auth;
using Altinn.Platform.Profile.Models;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Moq;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine;

public class ProcessNextRequestFactoryTests
{
    private static readonly AppIdentifier TestAppIdentifier = new("ttd", "test-app");

    private static readonly Instance TestInstance = new()
    {
        Id = "1337/aabbccdd-1234-5678-9012-aabbccddeeff",
        AppId = "ttd/test-app",
        Org = "ttd",
        InstanceOwner = new InstanceOwner { PartyId = "1337" },
        Data = [],
    };

    /// <summary>
    /// The primary state blob is opaque to the factory (it is neither inspected nor rewritten -
    /// the auxiliary workflow inherits the primary workflow's final state via the engine), so any string works.
    /// </summary>
    private const string SignedTestState = "signed-state-blob";

    private static ProcessNextRequestFactory CreateFactory(
        Authenticated? authentication = null,
        bool registerEvents = true,
        Action<IServiceCollection>? configureServices = null,
        IWorkflowCallbackTokenGenerator? callbackTokenGenerator = null,
        OnProcessEnd? onProcessEnd = null,
        WorkflowDataEncryptor? encryptor = null,
        params IServiceTask[] serviceTasks
    )
    {
        var services = new ServiceCollection();
        services.AddSingleton<AppImplementationFactory>();
        foreach (IServiceTask st in serviceTasks)
        {
            services.AddSingleton(st);
        }
        configureServices?.Invoke(services);
        var sp = services.BuildServiceProvider();
        var appImplFactory = sp.GetRequiredService<AppImplementationFactory>();

        // Only these commands declare a per-command default (tier 2); the rest fall back to the engine's global
        // defaults, so this set is enough to exercise resolution in tests.
        var stepOptionsResolver = new ProcessStepOptionsResolver([
            new ExecuteServiceTask(appImplFactory, TestMailboxDeliveryEnvelope.Create()),
            new AwaitNotificationDelivery(
                Mock.Of<INotificationShipmentClient>(),
                Mock.Of<INotificationService>(),
                NullLogger<AwaitNotificationDelivery>.Instance
            ),
        ]);

        var authContextMock = new Mock<IAuthenticationContext>();
        authContextMock.Setup(x => x.Current).Returns(authentication ?? TestAuthentication.GetUserAuthentication());

        var appSettings = Options.Create(
            TestRuntimeConfiguration.Fill(new AppSettings { RegisterEventsWithEventsComponent = registerEvents })
        );

        var appMetadataMock = new Mock<IAppMetadata>();
        appMetadataMock
            .Setup(x => x.ApplicationMetadata)
            .Returns(new ApplicationMetadata(TestInstance.AppId) { OnProcessEnd = onProcessEnd });

        return new ProcessNextRequestFactory(
            appImplFactory,
            authContextMock.Object,
            TestAppIdentifier,
            appSettings,
            callbackTokenGenerator ?? CreateSigningTokenGenerator(),
            stepOptionsResolver,
            encryptor ?? TestWorkflowDataEncryptor.Create(),
            appMetadataMock.Object
        );
    }

    private static StepRequest GetStep(WorkflowEnqueueEnvelope bundle, string commandKey) =>
        bundle
            .Request.Workflows[0]
            .Steps.Single(s =>
            {
                if (s.Command.Data is not { } data)
                    return false;
                var appData = JsonSerializer.Deserialize<AppCommandData>(data);
                return appData?.CommandKey == commandKey;
            });

    /// <summary>
    /// Registers a handler of the hook kind with <paramref name="stepOptions"/>, a task hook running for the tasks
    /// <paramref name="runsForTask"/> accepts (every task when null).
    /// </summary>
    private static void AddHookHandler(
        IServiceCollection services,
        Type handlerType,
        Func<string, bool>? runsForTask = null,
        ProcessStepOptions? stepOptions = null
    )
    {
        Func<string, bool> runs = runsForTask ?? (_ => true);
        if (handlerType == typeof(IOnTaskStartingHandler))
        {
            var handler = new Mock<IOnTaskStartingHandler>();
            handler.Setup(h => h.ShouldRunForTask(It.IsAny<string>())).Returns((string taskId) => runs(taskId));
            handler.Setup(h => h.StepOptions).Returns(stepOptions);
            services.AddSingleton(handler.Object);
        }
        else if (handlerType == typeof(IOnTaskEndingHandler))
        {
            var handler = new Mock<IOnTaskEndingHandler>();
            handler.Setup(h => h.ShouldRunForTask(It.IsAny<string>())).Returns((string taskId) => runs(taskId));
            handler.Setup(h => h.StepOptions).Returns(stepOptions);
            services.AddSingleton(handler.Object);
        }
        else if (handlerType == typeof(IOnTaskAbandoningHandler))
        {
            var handler = new Mock<IOnTaskAbandoningHandler>();
            handler.Setup(h => h.ShouldRunForTask(It.IsAny<string>())).Returns((string taskId) => runs(taskId));
            handler.Setup(h => h.StepOptions).Returns(stepOptions);
            services.AddSingleton(handler.Object);
        }
        else if (handlerType == typeof(IOnProcessEndedHandler))
        {
            var handler = new Mock<IOnProcessEndedHandler>();
            handler.Setup(h => h.StepOptions).Returns(stepOptions);
            services.AddSingleton(handler.Object);
        }
        else
        {
            throw new ArgumentOutOfRangeException(nameof(handlerType), handlerType, null);
        }
    }

    private static readonly Type[] _hookHandlerTypes =
    [
        typeof(IOnTaskStartingHandler),
        typeof(IOnTaskEndingHandler),
        typeof(IOnTaskAbandoningHandler),
        typeof(IOnProcessEndedHandler),
    ];

    public static TheoryData<Type> HookHandlerTypes => new(_hookHandlerTypes);

    /// <summary>A transition that plans the hook kind's step, and that step's command key.</summary>
    private static (ProcessStateChange StateChange, string HookKey) TransitionPlanning(Type handlerType) =>
        handlerType == typeof(IOnTaskStartingHandler) ? (CreateTaskToTaskTransition(), OnTaskStartingHook.Key)
        : handlerType == typeof(IOnTaskEndingHandler) ? (CreateTaskToTaskTransition(), OnTaskEndingHook.Key)
        : handlerType == typeof(IOnTaskAbandoningHandler) ? (CreateTaskAbandonToNextTask(), OnTaskAbandonHook.Key)
        : (CreateTaskToEndTransition(), OnProcessEndedHook.Key);

    /// <summary>One handler of every hook kind, the task hooks running for every task, so every hook step is planned.</summary>
    private static void AddEveryHookHandler(IServiceCollection services)
    {
        foreach (Type handlerType in _hookHandlerTypes)
        {
            AddHookHandler(services, handlerType);
        }
    }

    private static ProcessStateChange CreateTaskToTaskTransition(
        string fromTaskId = "Task_1",
        string toTaskId = "Task_2",
        string? toAltinnTaskType = null
    )
    {
        return new ProcessStateChange
        {
            OldProcessState = new ProcessState
            {
                CurrentTask = new ProcessElementInfo { ElementId = fromTaskId, AltinnTaskType = "data" },
            },
            NewProcessState = new ProcessState
            {
                CurrentTask = new ProcessElementInfo
                {
                    ElementId = toTaskId,
                    AltinnTaskType = toAltinnTaskType ?? "data",
                },
            },
            Events =
            [
                new InstanceEvent
                {
                    EventType = InstanceEventType.process_EndTask.ToString(),
                    ProcessInfo = new ProcessState
                    {
                        CurrentTask = new ProcessElementInfo { ElementId = fromTaskId, AltinnTaskType = "data" },
                    },
                },
                new InstanceEvent
                {
                    EventType = InstanceEventType.process_StartTask.ToString(),
                    ProcessInfo = new ProcessState
                    {
                        CurrentTask = new ProcessElementInfo
                        {
                            ElementId = toTaskId,
                            AltinnTaskType = toAltinnTaskType ?? "data",
                        },
                    },
                },
            ],
        };
    }

    private static ProcessStateChange CreateSameTaskLoopRevisit(string taskId = "Task_SubformPdf")
    {
        return new ProcessStateChange
        {
            OldProcessState = new ProcessState
            {
                CurrentTask = new ProcessElementInfo
                {
                    ElementId = taskId,
                    AltinnTaskType = "subformPdf",
                    Flow = 4,
                },
            },
            NewProcessState = new ProcessState
            {
                CurrentTask = new ProcessElementInfo
                {
                    ElementId = taskId,
                    AltinnTaskType = "subformPdf",
                    Flow = 5,
                },
            },
            Events =
            [
                new InstanceEvent
                {
                    EventType = InstanceEventType.process_EndTask.ToString(),
                    ProcessInfo = new ProcessState
                    {
                        CurrentTask = new ProcessElementInfo
                        {
                            ElementId = taskId,
                            AltinnTaskType = "subformPdf",
                            Flow = 4,
                        },
                    },
                },
                new InstanceEvent
                {
                    EventType = InstanceEventType.process_StartTask.ToString(),
                    ProcessInfo = new ProcessState
                    {
                        CurrentTask = new ProcessElementInfo
                        {
                            ElementId = taskId,
                            AltinnTaskType = "subformPdf",
                            Flow = 5,
                        },
                    },
                },
            ],
        };
    }

    private static ProcessStateChange CreateTaskToEndTransition(
        string fromTaskId = "Task_1",
        string endEvent = "EndEvent_1"
    )
    {
        return new ProcessStateChange
        {
            OldProcessState = new ProcessState
            {
                CurrentTask = new ProcessElementInfo { ElementId = fromTaskId, AltinnTaskType = "data" },
            },
            NewProcessState = new ProcessState { CurrentTask = null, EndEvent = endEvent },
            Events =
            [
                new InstanceEvent
                {
                    EventType = InstanceEventType.process_EndTask.ToString(),
                    ProcessInfo = new ProcessState
                    {
                        CurrentTask = new ProcessElementInfo { ElementId = fromTaskId, AltinnTaskType = "data" },
                    },
                },
                // ProcessEngine stamps every event with the process state it produced, so the end
                // event's ProcessInfo carries the ended state: no current task, EndEvent set.
                new InstanceEvent
                {
                    EventType = InstanceEventType.process_EndEvent.ToString(),
                    ProcessInfo = new ProcessState { CurrentTask = null, EndEvent = endEvent },
                },
            ],
        };
    }

    private static ProcessStateChange CreateInitialTaskStart(
        string taskId = "Task_1",
        string? altinnTaskType = null,
        string startEvent = "StartEvent_1"
    )
    {
        return new ProcessStateChange
        {
            OldProcessState = new ProcessState { CurrentTask = null },
            NewProcessState = new ProcessState
            {
                StartEvent = startEvent,
                CurrentTask = new ProcessElementInfo { ElementId = taskId, AltinnTaskType = altinnTaskType ?? "data" },
            },
            Events =
            [
                new InstanceEvent { EventType = InstanceEventType.process_StartEvent.ToString() },
                new InstanceEvent
                {
                    EventType = InstanceEventType.process_StartTask.ToString(),
                    ProcessInfo = new ProcessState
                    {
                        CurrentTask = new ProcessElementInfo
                        {
                            ElementId = taskId,
                            AltinnTaskType = altinnTaskType ?? "data",
                        },
                    },
                },
            ],
        };
    }

    private static ProcessStateChange CreateTaskAbandonToNextTask(
        string fromTaskId = "Task_1",
        string toTaskId = "Task_2"
    )
    {
        return new ProcessStateChange
        {
            OldProcessState = new ProcessState
            {
                CurrentTask = new ProcessElementInfo { ElementId = fromTaskId, AltinnTaskType = "data" },
            },
            NewProcessState = new ProcessState
            {
                CurrentTask = new ProcessElementInfo { ElementId = toTaskId, AltinnTaskType = "data" },
            },
            Events =
            [
                new InstanceEvent
                {
                    EventType = InstanceEventType.process_AbandonTask.ToString(),
                    ProcessInfo = new ProcessState
                    {
                        CurrentTask = new ProcessElementInfo { ElementId = fromTaskId, AltinnTaskType = "data" },
                    },
                },
                new InstanceEvent
                {
                    EventType = InstanceEventType.process_StartTask.ToString(),
                    ProcessInfo = new ProcessState
                    {
                        CurrentTask = new ProcessElementInfo { ElementId = toTaskId, AltinnTaskType = "data" },
                    },
                },
            ],
        };
    }

    private static List<string> ExtractCommandKeys(WorkflowEnqueueEnvelope bundle) =>
        ExtractCommandKeys(bundle.Request.Workflows[0]);

    /// <summary>
    /// Each app step's command key paired with the BPMN element label it carries, null where the step
    /// carries none. Asserting the pair rather than the label alone keeps the sequence and the labeling
    /// in one expectation, so a step that moves between the two lifecycle groups cannot keep a stale
    /// element while still passing.
    /// </summary>
    private static List<(string CommandKey, string? Element)> ExtractCommandElements(WorkflowRequest workflow)
    {
        var pairs = new List<(string, string?)>();

        foreach (StepRequest step in workflow.Steps)
        {
            if (step.Command.Type != "app" || step.Command.Data is not { } data)
                continue;
            if (JsonSerializer.Deserialize<AppCommandData>(data)?.CommandKey is not { } key)
                continue;

            string? element =
                step.Labels is { } labels
                && labels.TryGetValue(ProcessNextRequestFactory.ProcessNextElementLabel, out string? value)
                    ? value
                    : null;

            pairs.Add((key, element));
        }

        return pairs;
    }

    private static List<string> ExtractCommandKeys(WorkflowRequest workflow)
    {
        return workflow
            .Steps.Select(s =>
            {
                if (s.Command.Type != "app" || s.Command.Data is not { } data)
                    return null;
                var appData = JsonSerializer.Deserialize<AppCommandData>(data);
                return appData?.CommandKey;
            })
            .Where(k => k != null)
            .ToList()!;
    }

    private static List<string> ExtractAllCommandKeys(WorkflowEnqueueEnvelope bundle) =>
        bundle
            .Request.Workflows.SelectMany(ExtractCommandKeys)
            .Concat(
                TryExtractAuxiliaryEnqueueRequest(bundle) is { } auxiliaryRequest
                    ? auxiliaryRequest.Workflows.SelectMany(ExtractCommandKeys)
                    : []
            )
            .ToList();

    /// <summary>
    /// Unwraps the enqueue request embedded in the primary workflow's EnqueueAuxiliaryWorkflows step
    /// payload (the request that step submits to the engine after the task start), or null when
    /// the transition has no auxiliary steps.
    /// </summary>
    private static WorkflowEnqueueRequest? TryExtractAuxiliaryEnqueueRequest(WorkflowEnqueueEnvelope bundle)
    {
        StepRequest? enqueueStep = bundle
            .Request.Workflows.SelectMany(workflow => workflow.Steps)
            .SingleOrDefault(step =>
                step.Command.Type == "app"
                && step.Command.Data is { } data
                && JsonSerializer.Deserialize<AppCommandData>(data)?.CommandKey == EnqueueAuxiliaryWorkflows.Key
            );
        if (enqueueStep is null)
            return null;

        var commandData = JsonSerializer.Deserialize<AppCommandData>(enqueueStep.Command.Data!.Value)!;
        return CommandPayloadSerializer
            .Deserialize<EnqueueAuxiliaryWorkflowsPayload>(commandData.Payload)!
            .EnqueueRequest;
    }

    private static List<WorkflowRequest> ExtractAuxiliaryWorkflows(WorkflowEnqueueEnvelope bundle)
    {
        WorkflowEnqueueRequest? request = TryExtractAuxiliaryEnqueueRequest(bundle);
        Assert.NotNull(request);
        Assert.NotEmpty(request.Workflows);
        return [.. request.Workflows];
    }

    /// <summary>
    /// The command keys of the auxiliary steps across all auxiliary workflows, in declaration order (one
    /// single-step workflow per auxiliary step).
    /// </summary>
    private static List<string> ExtractAuxiliaryCommandKeys(WorkflowEnqueueEnvelope bundle) =>
        ExtractAuxiliaryWorkflows(bundle).SelectMany(ExtractCommandKeys).ToList();

    private static List<ExecuteServiceTaskPayload> ExtractExecuteServiceTaskPayloads(WorkflowEnqueueEnvelope bundle)
    {
        return bundle
            .Request.Workflows[0]
            .Steps.Where(s => s.Command.Type == "app" && s.Command.Data is not null)
            .Select(s => JsonSerializer.Deserialize<AppCommandData>(s.Command.Data!.Value))
            .Where(appData => appData?.CommandKey == ExecuteServiceTask.Key)
            .Select(appData => CommandPayloadSerializer.Deserialize<ExecuteServiceTaskPayload>(appData!.Payload)!)
            .ToList();
    }

    private static ProcessStateChangePayload ExtractCommitProcessStatePayload(WorkflowEnqueueEnvelope bundle)
    {
        AppCommandData appData = bundle
            .Request.Workflows[0]
            .Steps.Where(s => s.Command.Type == "app" && s.Command.Data is not null)
            .Select(s => JsonSerializer.Deserialize<AppCommandData>(s.Command.Data!.Value))
            .OfType<AppCommandData>()
            .Single(appData => appData.CommandKey == CommitProcessState.Key);

        return Assert.IsType<ProcessStateChangePayload>(
            CommandPayloadSerializer.Deserialize<CommandRequestPayload>(appData.Payload)
        );
    }

    private static List<StepRequest> ExtractExecuteServiceTaskSteps(WorkflowEnqueueEnvelope bundle)
    {
        return bundle
            .Request.Workflows[0]
            .Steps.Where(s =>
            {
                if (s.Command.Type != "app" || s.Command.Data is null)
                    return false;

                var appData = JsonSerializer.Deserialize<AppCommandData>(s.Command.Data.Value);
                return appData?.CommandKey == ExecuteServiceTask.Key;
            })
            .ToList();
    }

    [Fact]
    public async Task EveryEnqueue_MintsItsTokenForTheActorAndCommandsItCarries()
    {
        var factory = CreateFactory();
        var transition = CreateTaskToTaskTransition();
        var instance = new Instance { Id = TestInstance.Id, Process = transition.OldProcessState };
        var dependentActor = new Actor
        {
            SystemUserId = Guid.NewGuid(),
            SystemUserOwnerOrgNo = "991825827",
            AuthenticationLevel = 3,
            Language = "nb",
        };

        var acquire = await factory.CreateAcquire(
            instance,
            CreateTaskToTaskTransition(),
            SignedTestState,
            "acquire-key",
            language: null
        );
        var dependent = await factory.CreateDependent(
            TestInstance,
            transition,
            "saved-state",
            dependentActor,
            [WorkflowRef.FromDatabaseId(Guid.NewGuid())],
            "dependent-key"
        );

        Assert.Equal(TestAuthentication.DefaultUserId, GetActor(acquire).UserId);
        Assert.Equal(dependentActor, GetActor(dependent));
        AssertTokenBindsItsRequest(acquire);
        AssertTokenBindsItsRequest(dependent);
    }

    private static WorkflowCallbackTokenGenerator CreateSigningTokenGenerator()
    {
        var secretProvider = new Mock<IWorkflowCallbackSecretProvider>();
        secretProvider
            .Setup(x => x.GetSigningSecret())
            .Returns(
                new AppCode
                {
                    Id = "id-1",
                    Code = "a-secret-that-is-long-enough-for-hmac",
                    IssuedAt = DateTimeOffset.UtcNow,
                    ExpiresAt = DateTimeOffset.UtcNow.AddDays(1),
                }
            );
        return new WorkflowCallbackTokenGenerator(secretProvider.Object);
    }

    /// <summary>
    /// Decodes the token the request actually carries and checks it against the request's own steps.
    /// </summary>
    private static void AssertTokenBindsItsRequest(WorkflowEnqueueEnvelope envelope)
    {
        var jwt = new JsonWebTokenHandler().ReadJsonWebToken(GetContext(envelope).CallbackToken);

        Assert.True(jwt.TryGetPayloadValue(JwtClaimTypes.WorkflowCallback.Commands, out string[]? commands));
        Assert.Equal(
            envelope.Request.Workflows.SelectMany(ExtractCommandKeys).Distinct().Order(StringComparer.Ordinal),
            commands
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateAcquire_ProducesOneStepWithThePreparedTransitionAndLabels(bool toProcessEnd)
    {
        var factory = CreateFactory();
        var transition = toProcessEnd ? CreateTaskToEndTransition() : CreateTaskToTaskTransition();
        var instance = new Instance { Id = TestInstance.Id, Process = transition.OldProcessState };
        var acquire = await factory.CreateAcquire(instance, transition, SignedTestState, "acquire-key", language: null);
        var workflow = Assert.Single(acquire.Request.Workflows);
        Assert.Equal("Process next: Mark instance as processing", workflow.OperationId);
        var step = Assert.Single(workflow.Steps);
        var command = JsonSerializer.Deserialize<AppCommandData>(step.Command.Data!.Value)!;
        Assert.Equal(ProcessingStatusAcquirer.Key, command.CommandKey);
        var payload = Assert.IsType<AcquireProcessingStatusPayload>(
            CommandPayloadSerializer.Deserialize<CommandRequestPayload>(command.Payload)
        );
        Assert.Equal(JsonSerializer.Serialize(transition), JsonSerializer.Serialize(payload.ProcessStateChange));
        Assert.Equal(SignedTestState, workflow.State);
        Assert.Null(workflow.IsHead);
        Assert.Null(workflow.DependsOn);
        Assert.Equal("acquire-key", acquire.IdempotencyKey);
        Assert.Equal("ttd/test-app", acquire.Namespace);
        Assert.Equal(new InstanceIdentifier(TestInstance).InstanceGuid.ToString(), acquire.CollectionKey);
        Assert.Equal(TestAuthentication.DefaultUserId, GetActor(acquire).UserId);

        var dependent = await factory.CreateDependent(
            TestInstance,
            transition,
            "saved-state",
            GetActor(acquire),
            [WorkflowRef.FromDatabaseId(Guid.NewGuid())],
            "dependent-key"
        );
        Assert.Equal("Task_1", acquire.Request.Labels![ProcessNextRequestFactory.ProcessNextSourceTaskLabel]);
        Assert.Equal("0", acquire.Request.Labels[ProcessNextRequestFactory.ProcessNextSourceFlowLabel]);
        if (toProcessEnd)
        {
            Assert.False(acquire.Request.Labels.ContainsKey(ProcessNextRequestFactory.ProcessNextTargetTaskLabel));
        }
        else
        {
            // The same target as the workflow that enters the task, so status reads name it from the start.
            Assert.Equal("Task_2", acquire.Request.Labels[ProcessNextRequestFactory.ProcessNextTargetTaskLabel]);
        }
        Assert.DoesNotContain(ProcessingStatusAcquirer.Key, ExtractCommandKeys(dependent));
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData(null, "nn")]
    [InlineData("", "nn")]
    [InlineData(" ", "nn")]
    public async Task CreateAcquire_UserActor_CarriesTheRequestedLanguage_OrTheProfileLanguageWithoutOne(
        string? requested,
        string expected
    )
    {
        var factory = CreateFactory(
            authentication: TestAuthentication.GetUserAuthentication(
                profileSettingPreference: new ProfileSettingPreference { Language = "nn" }
            )
        );

        var acquire = await factory.CreateAcquire(
            CreateTask1Instance(),
            CreateTaskToTaskTransition(),
            SignedTestState,
            "acquire-key",
            requested
        );

        Assert.Equal(expected, GetActor(acquire).Language);
    }

    [Theory]
    [InlineData(AuthenticationTypes.ServiceOwner, "en", "en")]
    [InlineData(AuthenticationTypes.ServiceOwner, null, "nb")]
    [InlineData(AuthenticationTypes.SystemUser, "en", "en")]
    [InlineData(AuthenticationTypes.SystemUser, null, "nb")]
    public async Task CreateAcquire_ActorOtherThanAUser_CarriesTheRequestedLanguage_OrNbWithoutOne(
        AuthenticationTypes kind,
        string? requested,
        string expected
    )
    {
        Authenticated authentication = kind switch
        {
            AuthenticationTypes.ServiceOwner => TestAuthentication.GetServiceOwnerAuthentication(),
            AuthenticationTypes.SystemUser => TestAuthentication.GetSystemUserAuthentication(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        var factory = CreateFactory(authentication: authentication);

        var acquire = await factory.CreateAcquire(
            CreateTask1Instance(),
            CreateTaskToTaskTransition(),
            SignedTestState,
            "acquire-key",
            requested
        );

        Assert.Equal(expected, GetActor(acquire).Language);
    }

    [Fact]
    public async Task CreateAcquire_RequestsDifferingOnlyInLanguage_AreOneRequestToTheEngine()
    {
        // A process/next retried in another language must reach the engine as the same W1, not as an idempotency
        // conflict: the engine hashes the body without its context, which holds the token and so the language.
        var factory = CreateFactory();
        Instance instance = CreateTask1Instance();

        var english = await factory.CreateAcquire(
            instance,
            CreateTaskToTaskTransition(),
            SignedTestState,
            "acquire-key",
            "en"
        );
        var bokmal = await factory.CreateAcquire(
            instance,
            CreateTaskToTaskTransition(),
            SignedTestState,
            "acquire-key",
            "nb"
        );

        Assert.Equal("en", GetActor(english).Language);
        Assert.Equal("nb", GetActor(bokmal).Language);
        Assert.Equal(english.IdempotencyKey, bokmal.IdempotencyKey);
        Assert.Equal(
            JsonSerializer.Serialize(english.Request with { Context = null }),
            JsonSerializer.Serialize(bokmal.Request with { Context = null })
        );
        AssertTokenBindsItsRequest(english);
        AssertTokenBindsItsRequest(bokmal);
    }

    [Fact]
    public async Task CreateDependent_KeepsTheLanguageOfTheActorItContinues()
    {
        var factory = CreateFactory(
            authentication: TestAuthentication.GetUserAuthentication(
                profileSettingPreference: new ProfileSettingPreference { Language = "nn" }
            )
        );
        var acquire = await factory.CreateAcquire(
            CreateTask1Instance(),
            CreateTaskToTaskTransition(),
            SignedTestState,
            "acquire-key",
            "en"
        );

        // W2 is built in W1's callback from the actor the engine echoes, not from the callback's authentication.
        var dependent = await factory.CreateDependent(
            TestInstance,
            CreateTaskToTaskTransition(),
            "saved-state",
            GetActor(acquire),
            [WorkflowRef.FromDatabaseId(Guid.NewGuid())],
            "dependent-key"
        );

        Assert.Equal("en", GetActor(dependent).Language);
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData(null, "nn")]
    [InlineData(" ", "nn")]
    public async Task CreateChainInitiating_ActorCarriesTheInstantiationLanguage_OrTheProfileLanguageWithoutOne(
        string? language,
        string expected
    )
    {
        var factory = CreateFactory(
            authentication: TestAuthentication.GetUserAuthentication(
                profileSettingPreference: new ProfileSettingPreference { Language = "nn" }
            )
        );

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            CreateInitialTaskStart(),
            "initiating-key",
            SignedTestState,
            isInstantiation: true,
            language: language
        );

        Assert.Equal(expected, GetActor(bundle).Language);
    }

    private static Instance CreateTask1Instance() =>
        new() { Id = TestInstance.Id, Process = CreateTaskToTaskTransition().OldProcessState };

    private static AppWorkflowContext GetContext(WorkflowEnqueueEnvelope envelope) =>
        JsonSerializer.Deserialize<AppWorkflowContext>(envelope.Request.Context!.Value)!;

    private static Actor GetActor(WorkflowEnqueueEnvelope envelope) =>
        WorkflowCallbackActorClaim.Deserialize(
            new JsonWebTokenHandler()
                .ReadJsonWebToken(GetContext(envelope).CallbackToken)
                .GetClaim(JwtClaimTypes.WorkflowCallback.Actor)
                .Value
        )!;

    [Fact]
    public async Task Create_TaskToTaskTransition_ProducesCorrectCommandSequence()
    {
        // Arrange
        var factory = CreateFactory(configureServices: AddEveryHookHandler);
        var stateChange = CreateTaskToTaskTransition();

        // Act
        var bundle = await factory.CreateDependent(
            TestInstance,
            stateChange,
            SignedTestState,
            new Actor { UserId = 42 },
            [WorkflowRef.FromDatabaseId(Guid.NewGuid())],
            "test-process-next-idempotency-key"
        );

        // Assert
        var keys = ExtractCommandKeys(bundle);
        var expected = new List<string>
        {
            // Task end commands
            EndTask.Key,
            CommonTaskFinalization.Key,
            OnTaskEndingHook.Key,
            // CommitProcessState (commit boundary, between end and start)
            CommitProcessState.Key,
            // Task start commands
            CleanupGeneratedFromTask.Key,
            OnTaskStartingHook.Key,
            CommonTaskInitialization.Key,
            StartTask.Key,
            // Enqueues the auxiliary workflows once the task has started
            EnqueueAuxiliaryWorkflows.Key,
            // Releases the instance as the workflow's last step
            ReleaseProcessingStatus.Key,
        };
        Assert.Equal(expected, keys);

        // MovedToAltinnEvent is auxiliary and runs in its own auxiliary workflow.
        Assert.Single(bundle.Request.Workflows);
        Assert.Equal([MovedToAltinnEvent.Key], ExtractAuxiliaryCommandKeys(bundle));
    }

    [Fact]
    public async Task Create_TaskToTaskTransition_LabelsLifecycleStepsWithTheElementTheyRunFor()
    {
        // Arrange
        var factory = CreateFactory(configureServices: AddEveryHookHandler);
        var stateChange = CreateTaskToTaskTransition();

        // Act
        var bundle = await factory.CreateDependent(
            TestInstance,
            stateChange,
            SignedTestState,
            new Actor { UserId = 42 },
            [WorkflowRef.FromDatabaseId(Guid.NewGuid())],
            "test-process-next-idempotency-key"
        );

        // Assert
        List<(string CommandKey, string? Element)> expected =
        [
            // Task end commands run for the task being left.
            (EndTask.Key, "Task_1"),
            (CommonTaskFinalization.Key, "Task_1"),
            (OnTaskEndingHook.Key, "Task_1"),
            // The transition's own steps belong to neither element.
            (CommitProcessState.Key, null),
            // Task start commands run for the task being entered.
            (CleanupGeneratedFromTask.Key, "Task_2"),
            (OnTaskStartingHook.Key, "Task_2"),
            (CommonTaskInitialization.Key, "Task_2"),
            (StartTask.Key, "Task_2"),
            (EnqueueAuxiliaryWorkflows.Key, null),
            (ReleaseProcessingStatus.Key, null),
        ];
        Assert.Equal(expected, ExtractCommandElements(bundle.Request.Workflows[0]));

        // Auxiliary workflows name no element either.
        Assert.All(
            ExtractAuxiliaryWorkflows(bundle),
            wf => Assert.All(ExtractCommandElements(wf), pair => Assert.Null(pair.Element))
        );
    }

    [Fact]
    public async Task Create_TaskToEndTransition_LabelsProcessEndStepsWithTheEndEvent()
    {
        // Arrange
        var factory = CreateFactory(configureServices: AddEveryHookHandler);
        var stateChange = CreateTaskToEndTransition();

        // Act
        var bundle = await factory.CreateDependent(
            TestInstance,
            stateChange,
            SignedTestState,
            new Actor { UserId = 42 },
            [WorkflowRef.FromDatabaseId(Guid.NewGuid())],
            "test-process-next-idempotency-key"
        );

        // Assert
        List<(string CommandKey, string? Element)> expected =
        [
            (EndTask.Key, "Task_1"),
            (CommonTaskFinalization.Key, "Task_1"),
            (OnTaskEndingHook.Key, "Task_1"),
            // A process end has no current task, so the end event is the element these steps run for.
            (CommitProcessState.Key, null),
            (OnProcessEndedHook.Key, null),
            (DeleteDataOnProcessEnd.Key, null),
            (ReleaseProcessingStatus.Key, null),
            (EnqueueAuxiliaryWorkflows.Key, null),
        ];
        Assert.Equal(expected, ExtractCommandElements(bundle.Request.Workflows[0]));
    }

    [Fact]
    public async Task Create_ServiceTask_LeavesPostCommitStepsUnlabeled()
    {
        // Arrange
        var factory = CreateFactory(serviceTasks: new FakeServiceTask("signing"));
        var stateChange = CreateTaskToTaskTransition(toAltinnTaskType: "signing");

        // Act
        var bundle = await factory.CreateDependent(
            TestInstance,
            stateChange,
            SignedTestState,
            new Actor { UserId = 42 },
            [WorkflowRef.FromDatabaseId(Guid.NewGuid())],
            "test-process-next-idempotency-key"
        );

        // Assert: ExecuteServiceTask runs for the entering task but stays unlabeled, because it sits
        // after the task start — labeling it would draw that task's name a second time, around work the
        // task-start bracket already named.
        List<(string CommandKey, string? Element)> pairs = ExtractCommandElements(bundle.Request.Workflows[0]);
        Assert.Equal((ExecuteServiceTask.Key, null), pairs[^1]);
        Assert.Equal("Task_2", pairs.Single(p => p.CommandKey == CommonTaskInitialization.Key).Element);
    }

    [Fact]
    public async Task Create_ProcessStateChangeCommands_UseProcessStateChangePayloadDiscriminator()
    {
        // Arrange
        var factory = CreateFactory();
        var stateChange = CreateTaskToTaskTransition();

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            "{}"
        );

        // Assert
        string? payload = bundle
            .Request.Workflows[0]
            .Steps.Where(s => s.Command.Type == "app" && s.Command.Data is not null)
            .Select(s => JsonSerializer.Deserialize<AppCommandData>(s.Command.Data!.Value))
            .Single(appData => appData?.CommandKey == CommitProcessState.Key)!
            .Payload;

        Assert.NotNull(payload);
        using var document = JsonDocument.Parse(payload);
        Assert.Equal("processStateChange", document.RootElement.GetProperty("$type").GetString());
    }

    [Fact]
    public async Task Create_SameTaskLoopRevisit_RunsCommonTaskInitializationBeforeServiceTaskExecution()
    {
        // Arrange
        var factory = CreateFactory(
            configureServices: AddEveryHookHandler,
            serviceTasks: new FakeServiceTask("subformPdf")
        );
        var stateChange = CreateSameTaskLoopRevisit();

        // Act
        var bundle = await factory.CreateDependent(
            TestInstance,
            stateChange,
            "{}",
            new Actor { UserId = 42 },
            [WorkflowRef.FromDatabaseId(Guid.NewGuid())],
            "test-process-next-idempotency-key"
        );

        // Assert
        var keys = ExtractCommandKeys(bundle);
        // A service task composes no lifecycle stages by default, so no EndTask or StartTask step is planned.
        var expected = new List<string>
        {
            CommonTaskFinalization.Key,
            OnTaskEndingHook.Key,
            CommitProcessState.Key,
            CleanupGeneratedFromTask.Key,
            OnTaskStartingHook.Key,
            CommonTaskInitialization.Key,
            EnqueueAuxiliaryWorkflows.Key,
            ExecuteServiceTask.Key,
        };
        // The service task's continuation releases, so this workflow has no ReleaseProcessingStatus.
        Assert.Equal(expected, keys);

        // MovedToAltinnEvent is auxiliary and runs in its own auxiliary workflow.
        Assert.Equal([MovedToAltinnEvent.Key], ExtractAuxiliaryCommandKeys(bundle));

        var workflow = bundle.Request.Workflows.Single();
        Assert.Equal("Process next: Task_SubformPdf -> Task_SubformPdf", workflow.OperationId);
        Assert.Equal("Task_SubformPdf", bundle.Request.Labels![ProcessNextRequestFactory.ProcessNextSourceTaskLabel]);
        Assert.Equal("4", bundle.Request.Labels[ProcessNextRequestFactory.ProcessNextSourceFlowLabel]);
        Assert.Equal("Task_SubformPdf", bundle.Request.Labels[ProcessNextRequestFactory.ProcessNextTargetTaskLabel]);
    }

    [Fact]
    public async Task Create_TaskToEndTransition_ProducesCorrectCommandSequence()
    {
        // Arrange
        var factory = CreateFactory(configureServices: AddEveryHookHandler);
        var stateChange = CreateTaskToEndTransition();

        // Act
        var bundle = await factory.CreateDependent(
            TestInstance,
            stateChange,
            SignedTestState,
            new Actor { UserId = 42 },
            [WorkflowRef.FromDatabaseId(Guid.NewGuid())],
            "test-process-next-idempotency-key"
        );

        // Assert
        var keys = ExtractCommandKeys(bundle);
        var expected = new List<string>
        {
            // Task end commands
            EndTask.Key,
            CommonTaskFinalization.Key,
            OnTaskEndingHook.Key,
            // CommitProcessState saves the ended state and keeps processing
            CommitProcessState.Key,
            // Process end commands (post-commit)
            OnProcessEndedHook.Key,
            DeleteDataOnProcessEnd.Key,
            // The release is the workflow's last save
            ReleaseProcessingStatus.Key,
            // Enqueues the auxiliary workflows once the end is released
            EnqueueAuxiliaryWorkflows.Key,
        };
        Assert.Equal(expected, keys);

        // CompletedAltinnEvent is auxiliary and runs in its own auxiliary workflow.
        Assert.Single(bundle.Request.Workflows);
        Assert.Equal([CompletedAltinnEvent.Key], ExtractAuxiliaryCommandKeys(bundle));
    }

    [Fact]
    public async Task Create_TaskToEndTransition_WithOnProcessEndConfirm_ConfirmsLastBeforeTheRelease()
    {
        var factory = CreateFactory(
            configureServices: services => AddHookHandler(services, typeof(IOnProcessEndedHandler)),
            onProcessEnd: new OnProcessEnd { Confirm = true }
        );

        var bundle = await factory.CreateDependent(
            TestInstance,
            CreateTaskToEndTransition(),
            SignedTestState,
            new Actor { UserId = 42 },
            [WorkflowRef.FromDatabaseId(Guid.NewGuid())],
            "test-process-next-idempotency-key"
        );

        var keys = ExtractCommandKeys(bundle);
        Assert.Equal(
            [
                CommitProcessState.Key,
                OnProcessEndedHook.Key,
                DeleteDataOnProcessEnd.Key,
                ConfirmCompleteOnProcessEnd.Key,
                ReleaseProcessingStatus.Key,
                EnqueueAuxiliaryWorkflows.Key,
            ],
            keys[^6..]
        );
    }

    [Fact]
    public async Task Create_TaskToEndTransition_WithOnProcessEndConfirmFalse_PlansNoConfirmation()
    {
        var factory = CreateFactory(onProcessEnd: new OnProcessEnd { Confirm = false });

        var bundle = await factory.CreateDependent(
            TestInstance,
            CreateTaskToEndTransition(),
            SignedTestState,
            new Actor { UserId = 42 },
            [WorkflowRef.FromDatabaseId(Guid.NewGuid())],
            "test-process-next-idempotency-key"
        );

        Assert.Equal(
            [DeleteDataOnProcessEnd.Key, ReleaseProcessingStatus.Key, EnqueueAuxiliaryWorkflows.Key],
            ExtractCommandKeys(bundle)[^3..]
        );
    }

    [Fact]
    public async Task Create_InitialTaskStart_CommitsBeforeTaskStart_IncludesInstanceCreatedEvent()
    {
        // Arrange
        var factory = CreateFactory(configureServices: AddEveryHookHandler);
        var stateChange = CreateInitialTaskStart();

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState,
            isInstantiation: true
        );

        // Assert
        var keys = ExtractCommandKeys(bundle);
        var expected = new List<string>
        {
            ProcessingStatusAcquirer.Key,
            // CommitProcessState, with no task-end commands before it
            CommitProcessState.Key,
            // Task start commands
            CleanupGeneratedFromTask.Key,
            OnTaskStartingHook.Key,
            CommonTaskInitialization.Key,
            StartTask.Key,
            // Enqueues the auxiliary workflows once the task has started
            EnqueueAuxiliaryWorkflows.Key,
            // Releases the instance as the workflow's last step
            ReleaseProcessingStatus.Key,
        };
        Assert.Equal(expected, keys);

        // Both events are auxiliary and run in their own auxiliary workflows, in declaration order.
        Assert.Single(bundle.Request.Workflows);
        Assert.Equal([MovedToAltinnEvent.Key, InstanceCreatedAltinnEvent.Key], ExtractAuxiliaryCommandKeys(bundle));
    }

    [Fact]
    public async Task Create_Instantiation_LimitsTheRetriesAndAttemptsOfEveryStep()
    {
        var factory = CreateFactory(configureServices: AddEveryHookHandler);

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            CreateInitialTaskStart(),
            "test-process-next-idempotency-key",
            SignedTestState,
            isInstantiation: true
        );

        Assert.All(
            Assert.Single(bundle.Request.Workflows).Steps,
            step =>
            {
                Assert.Equal(ProcessNextRequestFactory.InstantiationStepRetryDuration, step.RetryStrategy?.MaxDuration);
                Assert.Equal(
                    ProcessNextRequestFactory.InstantiationStepMaxExecutionTime,
                    step.Command.MaxExecutionTime
                );
            }
        );
    }

    [Fact]
    public async Task Create_Instantiation_KeepsAStepsOwnShorterLimits()
    {
        TimeSpan attempt = TimeSpan.FromSeconds(5);
        TimeSpan retries = TimeSpan.FromSeconds(10);
        var factory = CreateFactory(configureServices: services =>
            AddHookHandler(
                services,
                typeof(IOnTaskStartingHandler),
                stepOptions: new ProcessStepOptions
                {
                    MaxExecutionTime = attempt,
                    RetryStrategy = ProcessStepRetryStrategy.Constant(TimeSpan.FromSeconds(1), maxDuration: retries),
                }
            )
        );

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            CreateInitialTaskStart(),
            "test-process-next-idempotency-key",
            SignedTestState,
            isInstantiation: true
        );

        StepRequest hook = Assert.Single(
            Assert.Single(bundle.Request.Workflows).Steps,
            step => step.OperationId == OnTaskStartingHook.Key
        );
        Assert.Equal(attempt, hook.Command.MaxExecutionTime);
        Assert.Equal(retries, hook.RetryStrategy?.MaxDuration);
    }

    [Fact]
    public async Task Create_InstantiationStraightToTheEnd_LimitsTheProcessEndSteps()
    {
        var factory = CreateFactory(
            configureServices: AddEveryHookHandler,
            onProcessEnd: new OnProcessEnd { Confirm = true }
        );
        var ended = new ProcessState { StartEvent = "StartEvent_1", EndEvent = "EndEvent_1" };
        var stateChange = new ProcessStateChange
        {
            OldProcessState = new ProcessState { CurrentTask = null },
            NewProcessState = ended,
            Events =
            [
                new InstanceEvent { EventType = InstanceEventType.process_StartEvent.ToString() },
                new InstanceEvent { EventType = InstanceEventType.process_EndEvent.ToString(), ProcessInfo = ended },
            ],
        };

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "key",
            SignedTestState,
            isInstantiation: true
        );

        Assert.All(
            Assert.Single(bundle.Request.Workflows).Steps,
            step =>
            {
                Assert.Equal(ProcessNextRequestFactory.InstantiationStepRetryDuration, step.RetryStrategy?.MaxDuration);
                Assert.Equal(
                    ProcessNextRequestFactory.InstantiationStepMaxExecutionTime,
                    step.Command.MaxExecutionTime
                );
            }
        );
    }

    [Fact]
    public async Task Create_InstantiationIntoAServiceTask_LeavesTheServiceTaskItsOwnRetries()
    {
        var factory = CreateFactory(serviceTasks: new FakeServiceTask("signing"));

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            CreateInitialTaskStart(altinnTaskType: "signing"),
            "test-process-next-idempotency-key",
            SignedTestState,
            isInstantiation: true
        );

        IEnumerable<StepRequest> steps = Assert.Single(bundle.Request.Workflows).Steps;
        StepRequest serviceTask = Assert.Single(ExtractExecuteServiceTaskSteps(bundle));
        Assert.NotEqual(
            ProcessNextRequestFactory.InstantiationStepRetryDuration,
            serviceTask.RetryStrategy?.MaxDuration
        );
        Assert.NotEqual(
            ProcessNextRequestFactory.InstantiationStepMaxExecutionTime,
            serviceTask.Command.MaxExecutionTime
        );
        Assert.All(
            steps.Where(step => step != serviceTask),
            step =>
                Assert.Equal(ProcessNextRequestFactory.InstantiationStepRetryDuration, step.RetryStrategy?.MaxDuration)
        );
    }

    [Fact]
    public async Task Create_NotInstantiation_LeavesTheStepsTheirOwnRetries()
    {
        var factory = CreateFactory();

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            CreateInitialTaskStart(),
            "test-process-next-idempotency-key",
            SignedTestState
        );

        Assert.All(Assert.Single(bundle.Request.Workflows).Steps, step => Assert.Null(step.RetryStrategy));
    }

    [Fact]
    public async Task Create_InitialTaskStart_NotInstantiation_DoesNotIncludeInstanceCreatedEvent()
    {
        // Arrange
        var factory = CreateFactory();
        var stateChange = CreateInitialTaskStart();

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert
        var keys = ExtractAllCommandKeys(bundle);
        Assert.DoesNotContain(InstanceCreatedAltinnEvent.Key, keys);
        Assert.DoesNotContain(NotifyInstanceOwnerOnInstantiation.Key, keys);
    }

    [Fact]
    public async Task Create_TaskAbandonToNextTask_ProducesCorrectCommandSequence()
    {
        // Arrange
        var factory = CreateFactory(configureServices: AddEveryHookHandler);
        var stateChange = CreateTaskAbandonToNextTask();

        // Act
        var bundle = await factory.CreateDependent(
            TestInstance,
            stateChange,
            SignedTestState,
            new Actor { UserId = 42 },
            [WorkflowRef.FromDatabaseId(Guid.NewGuid())],
            "test-process-next-idempotency-key"
        );

        // Assert
        var keys = ExtractCommandKeys(bundle);
        var expected = new List<string>
        {
            // Abandon commands
            AbandonTask.Key,
            OnTaskAbandonHook.Key,
            // CommitProcessState
            CommitProcessState.Key,
            // Task start commands
            CleanupGeneratedFromTask.Key,
            OnTaskStartingHook.Key,
            CommonTaskInitialization.Key,
            StartTask.Key,
            // Enqueues the auxiliary workflows once the task has started
            EnqueueAuxiliaryWorkflows.Key,
            // Releases the instance as the workflow's last step
            ReleaseProcessingStatus.Key,
        };
        Assert.Equal(expected, keys);

        // MovedToAltinnEvent is auxiliary and runs in its own auxiliary workflow.
        Assert.Single(bundle.Request.Workflows);
        Assert.Equal([MovedToAltinnEvent.Key], ExtractAuxiliaryCommandKeys(bundle));
    }

    [Fact]
    public async Task Create_NoHookHandlers_PlansNoHookSteps()
    {
        var factory = CreateFactory();
        string[] hookKeys =
        [
            OnTaskStartingHook.Key,
            OnTaskEndingHook.Key,
            OnTaskAbandonHook.Key,
            OnProcessEndedHook.Key,
        ];

        foreach (
            ProcessStateChange stateChange in new[]
            {
                CreateInitialTaskStart(),
                CreateTaskToTaskTransition(),
                CreateTaskAbandonToNextTask(),
                CreateTaskToEndTransition(),
            }
        )
        {
            var bundle = await factory.CreateChainInitiating(
                TestInstance,
                stateChange,
                "test-process-next-idempotency-key",
                SignedTestState
            );

            Assert.Empty(ExtractAllCommandKeys(bundle).Intersect(hookKeys));
        }
    }

    [Fact]
    public async Task Create_HookHandlersForTheTargetTaskOnly_PlanOnlyTheStartingHook()
    {
        var factory = CreateFactory(configureServices: services =>
        {
            AddHookHandler(services, typeof(IOnTaskStartingHandler), taskId => taskId == "Task_2");
            AddHookHandler(services, typeof(IOnTaskEndingHandler), taskId => taskId == "Task_2");
        });

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            CreateTaskToTaskTransition("Task_1", "Task_2"),
            "test-process-next-idempotency-key",
            SignedTestState
        );

        List<string> keys = ExtractCommandKeys(bundle);
        Assert.Contains(OnTaskStartingHook.Key, keys);
        Assert.DoesNotContain(OnTaskEndingHook.Key, keys);
    }

    public static TheoryData<Type, string, bool> LeavingHookMatches =>
        new()
        {
            { typeof(IOnTaskEndingHandler), "Task_1", true },
            { typeof(IOnTaskEndingHandler), "Task_2", false },
            { typeof(IOnTaskAbandoningHandler), "Task_1", true },
            { typeof(IOnTaskAbandoningHandler), "Task_2", false },
        };

    [Theory]
    [MemberData(nameof(LeavingHookMatches))]
    public async Task Create_EndingAndAbandonHooks_AreMatchedAgainstTheTaskBeingLeft(
        Type handlerType,
        string handlerTask,
        bool planned
    )
    {
        var factory = CreateFactory(configureServices: services =>
            AddHookHandler(services, handlerType, taskId => taskId == handlerTask)
        );
        (ProcessStateChange stateChange, string hookKey) = TransitionPlanning(handlerType);

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Both transitions leave Task_1 for Task_2.
        Assert.Equal(planned, ExtractCommandKeys(bundle).Contains(hookKey));
    }

    public static TheoryData<Type, bool> HookHandlerTypesWithAndWithoutOptionsOnTheFirstHandler()
    {
        var data = new TheoryData<Type, bool>();
        foreach (Type handlerType in _hookHandlerTypes)
        {
            data.Add(handlerType, true);
            data.Add(handlerType, false);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(HookHandlerTypesWithAndWithoutOptionsOnTheFirstHandler))]
    public async Task Create_TwoHandlersOfAKindRunForTheTask_PlansOneHookStepWithTheFirstDeclaredOptions(
        Type handlerType,
        bool firstHandlerDeclaresOptions
    )
    {
        var firstOptions = new ProcessStepOptions { MaxExecutionTime = TimeSpan.FromMinutes(2) };
        var secondOptions = new ProcessStepOptions { MaxExecutionTime = TimeSpan.FromMinutes(3) };
        var factory = CreateFactory(configureServices: services =>
        {
            AddHookHandler(services, handlerType, stepOptions: firstHandlerDeclaresOptions ? firstOptions : null);
            AddHookHandler(services, handlerType, stepOptions: secondOptions);
        });
        (ProcessStateChange stateChange, string hookKey) = TransitionPlanning(handlerType);

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        Assert.Equal(
            (firstHandlerDeclaresOptions ? firstOptions : secondOptions).MaxExecutionTime,
            GetStep(bundle, hookKey).Command.MaxExecutionTime
        );
    }

    [Theory]
    [InlineData(typeof(IOnTaskStartingHandler))]
    [InlineData(typeof(IOnTaskEndingHandler))]
    [InlineData(typeof(IOnTaskAbandoningHandler))]
    public async Task Create_HandlerThatDoesNotRunForTheTask_DoesNotGiveTheHookStepItsOptions(Type handlerType)
    {
        var options = new ProcessStepOptions { MaxExecutionTime = TimeSpan.FromMinutes(3) };
        var factory = CreateFactory(configureServices: services =>
        {
            AddHookHandler(
                services,
                handlerType,
                runsForTask: _ => false,
                stepOptions: new ProcessStepOptions { MaxExecutionTime = TimeSpan.FromMinutes(2) }
            );
            AddHookHandler(services, handlerType, stepOptions: options);
        });
        (ProcessStateChange stateChange, string hookKey) = TransitionPlanning(handlerType);

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        Assert.Equal(options.MaxExecutionTime, GetStep(bundle, hookKey).Command.MaxExecutionTime);
    }

    [Fact]
    public async Task Create_ServiceTask_AddsExecuteServiceTaskAfterCommitAndLeavesTheReleaseToItsContinuation()
    {
        // Arrange
        var factory = CreateFactory(serviceTasks: new FakeServiceTask("signing"));
        var stateChange = CreateInitialTaskStart(altinnTaskType: "signing");

        // Act
        var bundle = await factory.CreateDependent(
            TestInstance,
            stateChange,
            SignedTestState,
            new Actor { UserId = 42 },
            [WorkflowRef.FromDatabaseId(Guid.NewGuid())],
            "test-process-next-idempotency-key"
        );

        // Assert - ExecuteServiceTask is primary: it stays in the primary workflow, after the commit boundary.
        var keys = ExtractCommandKeys(bundle);
        Assert.Contains(ExecuteServiceTask.Key, keys);
        int saveIndex = keys.IndexOf(CommitProcessState.Key);
        int enqueueAuxiliaryIndex = keys.IndexOf(EnqueueAuxiliaryWorkflows.Key);
        int executeServiceTaskIndex = keys.IndexOf(ExecuteServiceTask.Key);
        Assert.True(enqueueAuxiliaryIndex > saveIndex);
        // The auxiliary workflows are scheduled before the service task runs, so they never wait on it.
        Assert.True(executeServiceTaskIndex > enqueueAuxiliaryIndex);

        // MovedToAltinnEvent is auxiliary and runs in its own auxiliary workflow instead.
        Assert.DoesNotContain(MovedToAltinnEvent.Key, keys);
        Assert.Single(bundle.Request.Workflows);
        Assert.Contains(MovedToAltinnEvent.Key, ExtractAuxiliaryCommandKeys(bundle));
        // The service task's continuation releases, so this workflow has none.
        Assert.DoesNotContain(ReleaseProcessingStatus.Key, keys);

        var payload = Assert.Single(ExtractExecuteServiceTaskPayloads(bundle));
        Assert.Equal("signing", payload.ServiceTaskType);

        var step = Assert.Single(ExtractExecuteServiceTaskSteps(bundle));
        Assert.Equal($"{ExecuteServiceTask.Key}: 0", step.OperationId);
        var appData = JsonSerializer.Deserialize<AppCommandData>(step.Command.Data!.Value);
        Assert.NotNull(appData?.Payload);
        using var payloadDocument = JsonDocument.Parse(appData.Payload);
        Assert.False(payloadDocument.RootElement.TryGetProperty("phase", out _));
    }

    /// <summary>
    /// A simple IServiceTask with configurable type and options — a real class, not a mock, because an unstubbed
    /// mock composes no step, which the factory refuses.
    /// </summary>
    private sealed class FakeServiceTask(string type, ProcessStepOptions? options = null) : IServiceTask
    {
        public string Type => type;

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline) => pipeline.Stage(Execute, options);

        public Task<ServiceTaskResult> Execute(StageContext context) => Task.FromResult(ServiceTaskResult.Completed());
    }

    /// <summary>
    /// A send→poll pipeline used by the expansion tests: two stages, each with its own timeout, and the poll's 48 h
    /// wait budget on the polling stage alone.
    /// </summary>
    private sealed class SigningTask : IServiceTask
    {
        public string Type => "signing";

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline) =>
            pipeline
                .Stage(
                    _ => Task.FromResult(ServiceTaskResult.Completed()),
                    new ProcessStepOptions { MaxExecutionTime = TimeSpan.FromMinutes(10) }
                )
                .Stage(
                    _ => Task.FromResult(ServiceTaskResult.Completed()),
                    new ProcessStepOptions
                    {
                        MaxExecutionTime = TimeSpan.FromMinutes(30),
                        WaitBudget = TimeSpan.FromHours(48),
                    }
                );
    }

    private static List<(
        string OperationId,
        ExecuteServiceTaskPayload Payload,
        StepRequest Step
    )> ExtractServiceTaskSteps(WorkflowEnqueueEnvelope bundle) =>
        bundle
            .Request.Workflows[0]
            .Steps.Select(s =>
            {
                if (s.Command.Data is not { } data)
                    return default;
                var appData = JsonSerializer.Deserialize<AppCommandData>(data);
                if (appData?.CommandKey != ExecuteServiceTask.Key)
                    return default;
                var payload = CommandPayloadSerializer.Deserialize<ExecuteServiceTaskPayload>(appData.Payload)!;
                return (s.OperationId, payload, s);
            })
            .Where(x => x != default)
            .ToList();

    /// <summary>
    /// The primary workflow carries the pipeline's first item only: the stage's completion starts the next item's
    /// own workflow.
    /// </summary>
    [Fact]
    public async Task Create_PipelineServiceTask_PrimaryWorkflowCarriesTheFirstItemOnly()
    {
        // Arrange
        var factory = CreateFactory(serviceTasks: new SigningTask());
        var stateChange = CreateInitialTaskStart(altinnTaskType: "signing");

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert
        var stageStep = Assert.Single(ExtractServiceTaskSteps(bundle));
        Assert.Equal(0, stageStep.Payload.ItemIndex);
        Assert.Equal($"{ExecuteServiceTask.Key}: 0", stageStep.OperationId);
        Assert.Equal("signing", stageStep.Payload.ServiceTaskType);

        // Primary: in the primary workflow, after the commit boundary, and its last step.
        var keys = ExtractCommandKeys(bundle);
        Assert.True(keys.IndexOf(ExecuteServiceTask.Key) > keys.IndexOf(CommitProcessState.Key));
        Assert.Equal(ExecuteServiceTask.Key, keys[^1]);
    }

    [Fact]
    public async Task Create_PipelineServiceTask_ResolvesTheFirstStagesOwnOptions()
    {
        // Arrange
        var factory = CreateFactory(serviceTasks: new SigningTask());
        var stateChange = CreateInitialTaskStart(altinnTaskType: "signing");

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert — the step carries exactly the options its own item declared: the stage's timeout, and not
        // the polling stage's wait budget, which the first stage, never deferring, could never use.
        var dispatch = Assert.Single(ExtractServiceTaskSteps(bundle)).Step;

        Assert.Equal(TimeSpan.FromMinutes(10), dispatch.Command.MaxExecutionTime);
        Assert.Null(dispatch.Command.WaitBudget);
    }

    private static Task<ServiceTaskResult> PlainStage(StageContext context) =>
        Task.FromResult(ServiceTaskResult.Completed());

    private static Task<ServiceTaskResult> SendStage(StageContext context, ReplyAddress replyAddress) =>
        Task.FromResult(ServiceTaskResult.Completed());

    private static Task<ServiceTaskReplyResult> OnReply(StageContext context, ServiceTaskReply reply) =>
        Task.FromResult(ServiceTaskReplyResult.Completed());

    /// <summary>
    /// A pipeline answered by a message: one external stage, whose options the send and each reply carry.
    /// </summary>
    private sealed class ArchivingTask : IServiceTask
    {
        public string Type => "archiving";

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline) =>
            pipeline.ExternalStage(
                SendStage,
                OnReply,
                TimeSpan.FromDays(3),
                options: new ProcessStepOptions { MaxExecutionTime = TimeSpan.FromMinutes(3) }
            );
    }

    /// <summary>
    /// An external stage with a stage on <em>each</em> side of it.
    /// </summary>
    private sealed class SurroundedSendArchivingTask : IServiceTask
    {
        public string Type => "archiving";

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline) =>
            pipeline
                .Stage(PlainStage)
                .ExternalStage(
                    SendStage,
                    OnReply,
                    TimeSpan.FromDays(3),
                    options: new ProcessStepOptions { MaxExecutionTime = TimeSpan.FromMinutes(7) }
                )
                .Stage(PlainStage);
    }

    /// <summary>
    /// Two external stages in sequence: the primary workflow carries only the archive's send, and every later step
    /// rides a workflow of its own. The two stages declare distinct timeouts.
    /// </summary>
    private sealed class ArchiveThenJournalTask : IServiceTask
    {
        public string Type => "archiving";

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline) =>
            pipeline
                .ExternalStage(
                    SendStage,
                    OnReply,
                    TimeSpan.FromDays(3),
                    options: new ProcessStepOptions { MaxExecutionTime = TimeSpan.FromMinutes(5) }
                )
                .ExternalStage(
                    SendStage,
                    OnReply,
                    TimeSpan.FromDays(3),
                    options: new ProcessStepOptions { MaxExecutionTime = TimeSpan.FromMinutes(3) }
                );
    }

    private static MintMailboxPayload ExtractMintPayload(WorkflowEnqueueEnvelope bundle)
    {
        StepRequest step = bundle
            .Request.Workflows[0]
            .Steps.Single(s => s.OperationId.StartsWith(MintMailbox.Key, StringComparison.Ordinal));
        var appData = JsonSerializer.Deserialize<AppCommandData>(step.Command.Data!.Value)!;
        Assert.Equal(MintMailbox.Key, appData.CommandKey);
        return CommandPayloadSerializer.Deserialize<MintMailboxPayload>(appData.Payload)!;
    }

    [Fact]
    public async Task Create_MailboxPipeline_EndsMainWithTheSendStage()
    {
        var factory = CreateFactory(serviceTasks: new ArchivingTask());
        var stateChange = CreateInitialTaskStart(altinnTaskType: "archiving");

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        var serviceTaskSteps = ExtractServiceTaskSteps(bundle);
        (string OperationId, ExecuteServiceTaskPayload Payload, StepRequest Step) sendStep = Assert.Single(
            serviceTaskSteps
        );
        Assert.Equal($"{ExecuteServiceTask.Key}: 0", sendStep.OperationId);
        // The send's own item and nothing else: its replies run on receive workflows rather than in the primary
        // workflow.
        Assert.Equal(0, sendStep.Payload.ItemIndex);

        // The primary workflow's last step is the send: completing it is what enqueues the first receiver, from
        // inside the still-unsettled step, so the frontier never reads empty while the stage waits.
        var keys = ExtractCommandKeys(bundle);
        Assert.Equal(ExecuteServiceTask.Key, keys[^1]);
    }

    /// <summary>
    /// The mint is its own step and hugs the stage that sends: after the task-start steps and immediately
    /// before the send, which ends the primary workflow.
    /// </summary>
    [Fact]
    public async Task Create_MailboxPipeline_EmitsTheMintStepImmediatelyBeforeTheDeclaringStage()
    {
        var factory = CreateFactory(serviceTasks: new ArchivingTask());
        var stateChange = CreateInitialTaskStart(altinnTaskType: "archiving");

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        List<string> operationIds = bundle.Request.Workflows[0].Steps.Select(s => s.OperationId).ToList();
        Assert.Equal([$"{MintMailbox.Key}: 0", $"{ExecuteServiceTask.Key}: 0"], operationIds[^2..]);
        Assert.Single(operationIds, id => id.StartsWith(MintMailbox.Key, StringComparison.Ordinal));
        Assert.True(operationIds.IndexOf($"{MintMailbox.Key}: 0") > operationIds.IndexOf(CommitProcessState.Key));

        MintMailboxPayload payload = ExtractMintPayload(bundle);
        Assert.Equal("archiving", payload.ServiceTaskType);
        Assert.Equal(0, payload.StageIndex);
    }

    /// <summary>
    /// One HTTP call, so the mint takes the engine's own defaults — not the declaring stage's options, which
    /// belong to the work that sends.
    /// </summary>
    [Fact]
    public async Task Create_MailboxPipeline_LeavesTheMintStepOnTheEngineDefaults()
    {
        var factory = CreateFactory(serviceTasks: new ArchivingTask());
        var stateChange = CreateInitialTaskStart(altinnTaskType: "archiving");

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        StepRequest mintStep = bundle.Request.Workflows[0].Steps.Single(s => s.OperationId == $"{MintMailbox.Key}: 0");
        Assert.Null(mintStep.Command.MaxExecutionTime);
        Assert.Null(mintStep.Command.WaitBudget);
        Assert.Null(mintStep.RetryStrategy);
    }

    [Fact]
    public async Task Create_PipelineWithoutMailbox_EmitsNoMintStep()
    {
        var factory = CreateFactory(serviceTasks: new SigningTask());
        var stateChange = CreateInitialTaskStart(altinnTaskType: "signing");

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        Assert.DoesNotContain(MintMailbox.Key, ExtractCommandKeys(bundle));
    }

    /// <summary>
    /// The assembled send's whole serialized payload, pinned exactly: the service task and the item it runs, and
    /// nothing else. What follows the send — the stage's first receiver — is worked out by that step when it runs,
    /// from the pipeline it resolves then. Pinned on the whole string so that a field added to the payload fails here
    /// too, not only a field removed.
    /// </summary>
    [Fact]
    public async Task Create_MailboxPipeline_SendStagePayload_IsTheItemIndexAndNothingElse()
    {
        var factory = CreateFactory(serviceTasks: new ArchivingTask());
        var stateChange = CreateInitialTaskStart(altinnTaskType: "archiving");

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        var sendStep = Assert.Single(ExtractServiceTaskSteps(bundle));
        string payloadJson = JsonSerializer.Deserialize<AppCommandData>(sendStep.Step.Command.Data!.Value)!.Payload!;
        Assert.Equal(
            "{\"$type\":\"executeServiceTask\",\"serviceTaskType\":\"archiving\",\"itemIndex\":0}",
            payloadJson
        );
    }

    /// <summary>
    /// The assembly half of two external stages: the primary workflow carries only the archive's send, whose
    /// completion starts that stage's receive workflow, with the journal's send belonging to the workflows further
    /// down the chain.
    /// </summary>
    [Fact]
    public async Task Create_TwoExternalStages_EndsMainAtTheFirstSend()
    {
        var factory = CreateFactory(serviceTasks: new ArchiveThenJournalTask());
        var stateChange = CreateInitialTaskStart(altinnTaskType: "archiving");

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // One stage step, the archive's send: the journal's send is a later item, in a workflow of its own.
        var serviceTaskSteps = ExtractServiceTaskSteps(bundle);
        (string OperationId, ExecuteServiceTaskPayload Payload, StepRequest Step) sendStep = Assert.Single(
            serviceTaskSteps
        );
        Assert.Equal($"{ExecuteServiceTask.Key}: 0", sendStep.OperationId);
        Assert.Equal(0, sendStep.Payload.ItemIndex);

        var keys = ExtractCommandKeys(bundle);
        Assert.Equal(ExecuteServiceTask.Key, keys[^1]);
        // Only the archive's mailbox is minted in the primary workflow: the journal's clock starts in the continuation.
        Assert.Single(keys, key => key == MintMailbox.Key);
        Assert.Equal(0, ExtractMintPayload(bundle).StageIndex);
    }

    [Fact]
    public async Task Create_PipelineWithoutMailbox_LeavesTheSecondStageToItsOwnWorkflow()
    {
        var factory = CreateFactory(serviceTasks: new SigningTask());
        var stateChange = CreateInitialTaskStart(altinnTaskType: "signing");

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        var serviceTaskSteps = ExtractServiceTaskSteps(bundle);
        // The signing pipeline's polling stage is its item 1, which the first stage's completion starts.
        Assert.DoesNotContain(serviceTaskSteps, s => s.Payload.ItemIndex == 1);
    }

    /// <summary>
    /// A plain stage composed before the send gets the primary workflow to itself: the mint and the send ride the
    /// continuation its completion enqueues, so the deadline clock starts only when the send is next.
    /// </summary>
    [Fact]
    public async Task Create_MailboxPipeline_WithAStageBeforeTheSend_EndsMainAtThatStage()
    {
        var factory = CreateFactory(serviceTasks: new SurroundedSendArchivingTask());
        var stateChange = CreateInitialTaskStart(altinnTaskType: "archiving");

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        var serviceTaskSteps = ExtractServiceTaskSteps(bundle);
        Assert.Equal([0], serviceTaskSteps.Select(s => s.Payload.ItemIndex).ToList());

        var keys = ExtractCommandKeys(bundle);
        Assert.Equal(ExecuteServiceTask.Key, keys[^1]);
        Assert.DoesNotContain(MintMailbox.Key, keys);
    }

    [Fact]
    public async Task Create_PrefillPassedCorrectly_InInitialTaskStart()
    {
        // Arrange
        var factory = CreateFactory();
        var stateChange = CreateInitialTaskStart();
        var prefill = new Dictionary<string, string> { ["key1"] = "value1" };

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState,
            prefill: prefill
        );

        // Assert
        var steps = bundle.Request.Workflows[0].Steps.ToList();
        var commonInitStep = steps
            .Where(s => s.Command.Type == "app" && s.Command.Data is not null)
            .Select(s =>
            {
                var appData = JsonSerializer.Deserialize<AppCommandData>(s.Command.Data!.Value);
                return appData;
            })
            .First(c => c?.CommandKey == CommonTaskInitialization.Key);

        Assert.NotNull(commonInitStep?.Payload);
        var payload = CommandPayloadSerializer.Deserialize<CommonTaskInitializationPayload>(commonInitStep.Payload);
        Assert.NotNull(payload);
        Assert.NotNull(payload.Prefill);
        Assert.Equal("value1", payload.Prefill["key1"]);
    }

    [Fact]
    public async Task Create_EncryptionOn_SendsEveryCommandPayloadEncryptedAndBoundToItsInstanceAndCommand()
    {
        // Arrange
        WorkflowDataEncryptor encryptor = TestWorkflowDataEncryptor.Create(encrypt: true);
        var factory = CreateFactory(encryptor: encryptor);
        var prefill = new Dictionary<string, string>
        {
            ["nationalIdentityNumber"] = "prefill-value-not-for-the-engine",
        };
        Guid instanceGuid = new InstanceIdentifier(TestInstance).InstanceGuid;

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            CreateInitialTaskStart(),
            "test-process-next-idempotency-key",
            SignedTestState,
            prefill: prefill,
            isInstantiation: true,
            notification: new InstantiationNotification()
        );

        // Assert
        List<AppCommandData> appCommands = bundle
            .Request.Workflows.SelectMany(w => w.Steps)
            .Where(s => s.Command.Type == "app" && s.Command.Data is not null)
            .Select(s => JsonSerializer.Deserialize<AppCommandData>(s.Command.Data!.Value)!)
            .Where(c => c.Payload is not null)
            .ToList();
        Assert.NotEmpty(appCommands);
        Assert.All(appCommands, c => Assert.True(WorkflowDataEncryptor.IsEncrypted(c.Payload!), c.CommandKey));
        Assert.DoesNotContain("prefill-value-not-for-the-engine", JsonSerializer.Serialize(bundle.Request));

        AppCommandData commonInit = Assert.Single(appCommands, c => c.CommandKey == CommonTaskInitialization.Key);
        string decrypted = encryptor.Unprotect(
            commonInit.Payload!,
            WorkflowDataKind.CommandPayload,
            WorkflowDataEncryptor.CommandPayloadBinding(instanceGuid, CommonTaskInitialization.Key)
        );
        var payload = CommandPayloadSerializer.Deserialize<CommonTaskInitializationPayload>(decrypted);
        Assert.Equal("prefill-value-not-for-the-engine", payload!.Prefill!["nationalIdentityNumber"]);

        Assert.Throws<WorkflowCallbackStateException>(() =>
            encryptor.Unprotect(
                commonInit.Payload!,
                WorkflowDataKind.CommandPayload,
                WorkflowDataEncryptor.CommandPayloadBinding(Guid.NewGuid(), CommonTaskInitialization.Key)
            )
        );

        AppCommandData enqueueAuxiliary = Assert.Single(
            appCommands,
            c => c.CommandKey == EnqueueAuxiliaryWorkflows.Key
        );
        var auxiliaryPayload = CommandPayloadSerializer.Deserialize<EnqueueAuxiliaryWorkflowsPayload>(
            encryptor.Unprotect(
                enqueueAuxiliary.Payload!,
                WorkflowDataKind.CommandPayload,
                WorkflowDataEncryptor.CommandPayloadBinding(instanceGuid, EnqueueAuxiliaryWorkflows.Key)
            )
        )!;
        List<AppCommandData> auxiliaryCommands = auxiliaryPayload
            .EnqueueRequest.Workflows.SelectMany(w => w.Steps)
            .Where(s => s.Command.Type == "app" && s.Command.Data is not null)
            .Select(s => JsonSerializer.Deserialize<AppCommandData>(s.Command.Data!.Value)!)
            .Where(c => c.Payload is not null)
            .ToList();
        Assert.NotEmpty(auxiliaryCommands);
        Assert.All(
            auxiliaryCommands,
            c =>
                encryptor.Unprotect(
                    c.Payload!,
                    WorkflowDataKind.CommandPayload,
                    WorkflowDataEncryptor.CommandPayloadBinding(instanceGuid, c.CommandKey)
                )
        );
        Assert.All(auxiliaryCommands, c => Assert.True(WorkflowDataEncryptor.IsEncrypted(c.Payload!), c.CommandKey));
    }

    [Fact]
    public async Task Create_SetsOperationIdIdempotencyKeyAndType()
    {
        // Arrange
        var factory = CreateFactory();
        var stateChange = CreateTaskToTaskTransition("Task_1", "Task_2");

        // Act
        const string idempotencyKey = "process-next-operation-test-instance-7";
        var bundle = await factory.CreateChainInitiating(TestInstance, stateChange, idempotencyKey, SignedTestState);

        // Assert
        Assert.Equal(idempotencyKey, bundle.IdempotencyKey);
        Assert.Equal("ttd/test-app", bundle.Namespace);
        Assert.NotNull(bundle.Request.Labels);
        InstanceIdentifier instanceIdentifier = new(TestInstance);
        Assert.Equal(
            instanceIdentifier.InstanceGuid.ToString("N"),
            bundle.Request.Labels[ProcessNextRequestFactory.ProcessNextInstanceGuidLabel]
        );
        Assert.Equal(instanceIdentifier.InstanceGuid.ToString(), bundle.CollectionKey);
        var workflow = bundle.Request.Workflows[0];
        Assert.Equal("Process next: Task_1 -> Task_2", workflow.OperationId);
        Assert.Equal(SignedTestState, workflow.State);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task CreateChainInitiating_MissingIdempotencyKey_Throws(string? idempotencyKey)
    {
        var factory = CreateFactory();

        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            factory.CreateChainInitiating(
                TestInstance,
                CreateTaskToTaskTransition(),
                idempotencyKey!,
                state: "signed-state"
            )
        );
    }

    [Fact]
    public void CreateProcessNextLabels_TaskToTask_LabelsSourceTargetAndInstance()
    {
        // Act
        Dictionary<string, string> labels = ProcessNextRequestFactory.CreateProcessNextLabels(
            new InstanceIdentifier(TestInstance),
            new ProcessElementInfo { ElementId = "Task_1", Flow = 2 },
            "Task_2"
        );

        // Assert
        Assert.Equal(4, labels.Count);
        Assert.Equal("Task_1", labels[ProcessNextRequestFactory.ProcessNextSourceTaskLabel]);
        Assert.Equal("2", labels[ProcessNextRequestFactory.ProcessNextSourceFlowLabel]);
        Assert.Equal("Task_2", labels[ProcessNextRequestFactory.ProcessNextTargetTaskLabel]);
        Assert.Equal(
            new InstanceIdentifier(TestInstance).InstanceGuid.ToString("N"),
            labels[ProcessNextRequestFactory.ProcessNextInstanceGuidLabel]
        );
    }

    [Fact]
    public void CreateProcessNextLabels_TaskToEnd_LabelsSourceAndInstanceOnly()
    {
        // Act
        Dictionary<string, string> labels = ProcessNextRequestFactory.CreateProcessNextLabels(
            new InstanceIdentifier(TestInstance),
            new ProcessElementInfo { ElementId = "Task_1", Flow = 2 },
            targetTaskId: null
        );

        // Assert
        Assert.Equal(3, labels.Count);
        Assert.Equal("Task_1", labels[ProcessNextRequestFactory.ProcessNextSourceTaskLabel]);
        Assert.Equal("2", labels[ProcessNextRequestFactory.ProcessNextSourceFlowLabel]);
        Assert.True(labels.ContainsKey(ProcessNextRequestFactory.ProcessNextInstanceGuidLabel));
    }

    [Theory]
    [InlineData(null, "0")]
    [InlineData(0, "0")]
    [InlineData(12, "12")]
    [InlineData(-12, "-12")]
    public void CreateProcessNextLabels_SourceFlow_IsInvariantAndDefaultsToZero(int? flow, string expected)
    {
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "minus";
        try
        {
            CultureInfo.CurrentCulture = culture;
            var labels = ProcessNextRequestFactory.CreateProcessNextLabels(
                new InstanceIdentifier(TestInstance),
                new ProcessElementInfo { ElementId = "Task_1", Flow = flow },
                targetTaskId: null
            );

            Assert.Equal(expected, labels[ProcessNextRequestFactory.ProcessNextSourceFlowLabel]);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public async Task Create_InitialTaskStart_OperationIdUsesStartEventName()
    {
        // Arrange
        var factory = CreateFactory();
        var stateChange = CreateInitialTaskStart("Task_1", startEvent: "StartEvent_1");

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert
        var workflow = bundle.Request.Workflows[0];
        Assert.Equal("Process next: StartEvent_1 -> Task_1", workflow.OperationId);
    }

    [Fact]
    public async Task Create_TaskToEndTransition_OperationIdUsesEndEventName()
    {
        // Arrange
        var factory = CreateFactory();
        var stateChange = CreateTaskToEndTransition("Task_1", "EndEvent_1");

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert
        var workflow = bundle.Request.Workflows[0];
        Assert.Equal("Process next: Task_1 -> EndEvent_1", workflow.OperationId);
    }

    [Fact]
    public async Task Create_ExtractsActorFromAuthenticationContext()
    {
        // Arrange
        var userAuth = TestAuthentication.GetUserAuthentication(userId: 42);
        var factory = CreateFactory(authentication: userAuth);
        var stateChange = CreateInitialTaskStart();

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert
        var actor = GetActor(bundle);
        Assert.Equal(42, actor.UserId);
        Assert.Equal(2, actor.AuthenticationLevel);
        Assert.Equal("12345678901", actor.NationalIdentityNumber);
        Assert.Equal("nb", actor.Language);
    }

    [Fact]
    public async Task Create_ExtractsServiceOwnerActorFromAuthenticationContext()
    {
        // Arrange
        var serviceOwnerAuth = TestAuthentication.GetServiceOwnerAuthentication();
        var factory = CreateFactory(authentication: serviceOwnerAuth);
        var stateChange = CreateInitialTaskStart();

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert
        var actor = GetActor(bundle);
        Assert.Equal(TestAuthentication.DefaultOrg, actor.OrgId);
        Assert.Equal(3, actor.AuthenticationLevel);
        Assert.Equal("nb", actor.Language);
    }

    [Fact]
    public async Task Create_ExtractsSystemUserActorFromAuthenticationContext()
    {
        // Arrange
        var systemUserAuth = TestAuthentication.GetSystemUserAuthentication();
        var factory = CreateFactory(authentication: systemUserAuth);
        var stateChange = CreateInitialTaskStart();

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert
        var actor = GetActor(bundle);
        Assert.Equal(Guid.Parse(TestAuthentication.DefaultSystemUserId), actor.SystemUserId);
        Assert.Equal(TestAuthentication.DefaultSystemUserOrgNumber, actor.SystemUserOwnerOrgNo);
        Assert.Equal(3, actor.AuthenticationLevel);
        Assert.Equal("nb", actor.Language);
    }

    [Fact]
    public async Task Create_RegisterEventsDisabled_ExcludesAltinnEventCommands()
    {
        // Arrange
        var factory = CreateFactory(registerEvents: false);
        var stateChange = CreateTaskToTaskTransition();

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert
        var keys = ExtractAllCommandKeys(bundle);
        Assert.DoesNotContain(MovedToAltinnEvent.Key, keys);
        Assert.DoesNotContain(CompletedAltinnEvent.Key, keys);
        Assert.DoesNotContain(InstanceCreatedAltinnEvent.Key, keys);
    }

    [Fact]
    public async Task Create_RegisterEventsDisabled_TaskToEnd_ExcludesCompletedEvent()
    {
        // Arrange
        var factory = CreateFactory(registerEvents: false);
        var stateChange = CreateTaskToEndTransition();

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert
        var keys = ExtractAllCommandKeys(bundle);
        Assert.DoesNotContain(CompletedAltinnEvent.Key, keys);
        Assert.DoesNotContain(MovedToAltinnEvent.Key, keys);
        // The release is the last step: with no auxiliary steps, nothing is enqueued after it.
        Assert.Equal([CommitProcessState.Key, DeleteDataOnProcessEnd.Key, ReleaseProcessingStatus.Key], keys[^3..]);
    }

    [Fact]
    public async Task Create_RegisterEventsDisabled_InitialTaskStart_ExcludesAllEvents()
    {
        // Arrange
        var factory = CreateFactory(registerEvents: false);
        var stateChange = CreateInitialTaskStart();

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert
        var keys = ExtractAllCommandKeys(bundle);
        Assert.DoesNotContain(MovedToAltinnEvent.Key, keys);
        Assert.DoesNotContain(InstanceCreatedAltinnEvent.Key, keys);
    }

    [Fact]
    public async Task Create_RegisterEventsDisabled_InstantiationWithNotification_IncludesNotificationCommand()
    {
        // Arrange
        var factory = CreateFactory(registerEvents: false);
        var stateChange = CreateInitialTaskStart();
        var notification = new InstantiationNotification();

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState,
            isInstantiation: true,
            notification: notification
        );

        // Assert
        var keys = ExtractAllCommandKeys(bundle);
        Assert.DoesNotContain(MovedToAltinnEvent.Key, keys);
        Assert.DoesNotContain(InstanceCreatedAltinnEvent.Key, keys);
        Assert.Contains(NotifyInstanceOwnerOnInstantiation.Key, keys);
    }

    [Fact]
    public async Task Create_TaskToEnd_HasNoPostCommitStorageMutationCommands()
    {
        var factory = CreateFactory();
        var stateChange = CreateTaskToEndTransition();

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert
        var keys = ExtractAllCommandKeys(bundle);
        Assert.DoesNotContain("DeleteDataElementsIfConfigured", keys);
        Assert.DoesNotContain("DeleteInstanceIfConfigured", keys);
        Assert.Equal(ProcessingStatusAcquirer.Key, keys[0]);
        Assert.Contains(CommitProcessState.Key, keys);
    }

    [Fact]
    public async Task Create_DependentWorkflow_DoesNotAcquireAndPreservesDependency()
    {
        var factory = CreateFactory();
        var stateChange = CreateTaskToTaskTransition();
        WorkflowRef dependency = Guid.NewGuid();

        var bundle = await factory.CreateDependent(
            TestInstance,
            stateChange,
            "signed-state",
            new Actor { UserId = 1337 },
            [dependency],
            "dependent-idempotency-key"
        );

        var keys = ExtractCommandKeys(bundle);
        Assert.DoesNotContain(ProcessingStatusAcquirer.Key, keys);
        Assert.Equal(EndTask.Key, keys[0]);
        Assert.Equal("dependent-idempotency-key", bundle.IdempotencyKey);
        Assert.Equal("signed-state", bundle.Request.Workflows.Single().State);
        Assert.Equal(dependency, Assert.Single(bundle.Request.Workflows.Single().DependsOn!));
    }

    [Fact]
    public async Task Create_AllAppCommandContexts_OmitLegacyLockToken()
    {
        var factory = CreateFactory();
        ProcessStateChange stateChange = CreateTaskToTaskTransition();
        WorkflowEnqueueEnvelope[] bundles =
        [
            await factory.CreateChainInitiating(TestInstance, stateChange, "initiating-key"),
            await factory.CreateDependent(
                TestInstance,
                stateChange,
                "signed-state",
                new Actor { UserId = 1337 },
                [Guid.NewGuid()],
                "dependent-key"
            ),
        ];

        Assert.All(
            bundles,
            bundle =>
            {
                Assert.Contains(
                    bundle.Request.Workflows.SelectMany(workflow => workflow.Steps),
                    step => step.Command.Type == "app"
                );
                Assert.False(bundle.Request.Context!.Value.TryGetProperty("lockToken", out _));
            }
        );
    }

    [Fact]
    public async Task Create_WithAuxiliaryCommands_EmbedsAnAuxiliaryIndependentRootAtTheCommitBoundary()
    {
        // Arrange
        var factory = CreateFactory();
        var stateChange = CreateTaskToTaskTransition("Task_1", "Task_2");

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert - one primary workflow; the auxiliary workflow travels inside the
        // EnqueueAuxiliaryWorkflows step payload and is only enqueued once the commit ran.
        var primary = Assert.Single(bundle.Request.Workflows);
        Assert.Equal("Process next: Task_1 -> Task_2", primary.OperationId);
        Assert.Null(primary.IsHead);

        WorkflowEnqueueRequest? auxiliaryRequest = TryExtractAuxiliaryEnqueueRequest(bundle);
        Assert.NotNull(auxiliaryRequest);
        // The embedded batch reuses the primary batch's labels and context (incl. callback token),
        // so ops label queries find the auxiliary workflow and its callbacks authenticate.
        Assert.Equal(bundle.Request.Labels, auxiliaryRequest.Labels);
        Assert.Null(auxiliaryRequest.Context);

        var auxiliary = Assert.Single(auxiliaryRequest.Workflows);
        Assert.Equal($"Process next auxiliary: Task_1 -> Task_2 · {MovedToAltinnEvent.Key}", auxiliary.OperationId);
        // An independent auxiliary root: no dependencies, does not pick up the current heads, and
        // never becomes a head itself.
        Assert.False(auxiliary.IsHead);
        Assert.False(auxiliary.DependsOnHeads);
        Assert.Null(auxiliary.DependsOn);
        // State and Links are runtime-only: EnqueueAuxiliaryWorkflows injects the commit-time
        // state blob and the primary workflow id when the step executes.
        Assert.Null(auxiliary.State);
        Assert.Null(auxiliary.Links);
    }

    [Fact]
    public async Task Create_NoAuxiliaryCommands_EmitsSingleWorkflowWithoutEnqueueStep()
    {
        // Arrange - no events, no service task, no instantiation extras -> no auxiliary steps
        var factory = CreateFactory(registerEvents: false);
        var stateChange = CreateTaskToTaskTransition();

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert - regression guard: the common path is identical to the pre-split behavior
        var workflow = Assert.Single(bundle.Request.Workflows);
        Assert.Null(workflow.Ref);
        Assert.Null(workflow.IsHead);
        Assert.Null(workflow.DependsOn);
        Assert.Equal(SignedTestState, workflow.State);
        Assert.DoesNotContain(EnqueueAuxiliaryWorkflows.Key, ExtractCommandKeys(bundle));
        Assert.Null(TryExtractAuxiliaryEnqueueRequest(bundle));
    }

    [Fact]
    public async Task Create_InstantiationWithNotification_EmitsOneAuxiliaryWorkflowPerOutcome()
    {
        // Arrange
        var factory = CreateFactory();
        var stateChange = CreateInitialTaskStart();
        var notification = new InstantiationNotification();

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState,
            isInstantiation: true,
            notification: notification
        );

        // Assert - the auxiliary outcomes are independent: each rides its own auxiliary workflow so a
        // dead-lettered event registration cannot starve the notification behind it. The notification's
        // delivery check follows its send in the same workflow, where it reads the shipment the send recorded.
        Assert.Single(bundle.Request.Workflows);
        List<WorkflowRequest> siblings = ExtractAuxiliaryWorkflows(bundle);
        Assert.Equal(
            [
                [MovedToAltinnEvent.Key],
                [InstanceCreatedAltinnEvent.Key],
                [NotifyInstanceOwnerOnInstantiation.Key, AwaitNotificationDelivery.Key],
            ],
            siblings.Select(ExtractCommandKeys)
        );
        // Without its own budget the check would get the engine's one-day default and give up early.
        Assert.Equal(AwaitNotificationDelivery.WaitBudget, siblings[2].Steps[1].Command.WaitBudget);
        Assert.All(
            siblings,
            sibling =>
            {
                Assert.False(sibling.IsHead);
                Assert.False(sibling.DependsOnHeads);
                Assert.Null(sibling.DependsOn);
            }
        );
    }

    [Fact]
    public async Task Create_AuxiliaryOperationIds_MatchTheMarkerPrefixAndNameTheCommand()
    {
        // The prefix is a human-readable naming convention for ops queries and logs only - not
        // load-bearing for identification (wait/settle scoping and failure classification key off
        // the engine-persisted IsHead == false directive). Guard the convention so ops queries
        // against the OperationId keep working, and guard the per-command suffix so siblings of the
        // same transition stay distinguishable in listings.
        var factory = CreateFactory();
        var stateChange = CreateTaskToTaskTransition();

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        Assert.All(
            ExtractAuxiliaryWorkflows(bundle),
            sibling =>
            {
                Assert.StartsWith(
                    ProcessNextRequestFactory.AuxiliaryOperationIdPrefix,
                    sibling.OperationId,
                    StringComparison.Ordinal
                );
                Assert.EndsWith(
                    $"· {Assert.Single(ExtractCommandKeys(sibling))}",
                    sibling.OperationId,
                    StringComparison.Ordinal
                );
            }
        );
    }

    // ---- Step options resolution (execution timeout / retry strategy): tier 1/2/3 ----

    [Fact]
    public async Task StepOptions_OrdinaryCommand_LeavesEngineDefaults()
    {
        // Arrange - tier 1: a command with no per-command default and no app handler
        var factory = CreateFactory();
        var stateChange = CreateTaskToTaskTransition();

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert - nothing stamped, so the engine applies its own global defaults
        var startTaskStep = GetStep(bundle, StartTask.Key);
        Assert.Null(startTaskStep.Command.MaxExecutionTime);
        Assert.Null(startTaskStep.RetryStrategy);
    }

    [Fact]
    public async Task StepOptions_ServiceTask_NoOverride_UsesCommandDefaultTimeout()
    {
        // Arrange - tier 2: service task without its own options → ExecuteServiceTask's 10 min default
        var factory = CreateFactory(serviceTasks: new FakeServiceTask("signing"));
        var stateChange = CreateInitialTaskStart(altinnTaskType: "signing");

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert
        var step = GetStep(bundle, ExecuteServiceTask.Key);
        Assert.Equal(ExecuteServiceTask.DefaultServiceTaskTimeout, step.Command.MaxExecutionTime);
        Assert.Equal(TimeSpan.FromMinutes(10), step.Command.MaxExecutionTime);
        Assert.Null(step.RetryStrategy);
    }

    [Fact]
    public async Task StepOptions_ServiceTask_OwnTimeout_OverridesCommandDefault()
    {
        // Arrange - tier 3: a greedy service task asks for two hours
        var factory = CreateFactory(
            serviceTasks: new FakeServiceTask(
                "signing",
                new ProcessStepOptions { MaxExecutionTime = TimeSpan.FromHours(2) }
            )
        );
        var stateChange = CreateInitialTaskStart(altinnTaskType: "signing");

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert
        var step = GetStep(bundle, ExecuteServiceTask.Key);
        Assert.Equal(TimeSpan.FromHours(2), step.Command.MaxExecutionTime);
        // The non-specified field falls through: no retry override and no tier-2 retry default → unset.
        Assert.Null(step.RetryStrategy);
    }

    [Fact]
    public async Task StepOptions_ServiceTask_OwnTimeoutAndRetry_HonorsBoth()
    {
        // Arrange - tier 3 sets BOTH timeout and retry; both must land on the wire, resolved per-field
        var factory = CreateFactory(
            serviceTasks: new FakeServiceTask(
                "signing",
                new ProcessStepOptions
                {
                    MaxExecutionTime = TimeSpan.FromHours(2),
                    RetryStrategy = ProcessStepRetryStrategy.Exponential(TimeSpan.FromSeconds(5), maxRetries: 3),
                }
            )
        );
        var stateChange = CreateInitialTaskStart(altinnTaskType: "signing");

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert - timeout overrides the 10 min tier-2 default AND retry is mapped to the wire model
        var step = GetStep(bundle, ExecuteServiceTask.Key);
        Assert.Equal(TimeSpan.FromHours(2), step.Command.MaxExecutionTime);
        Assert.NotNull(step.RetryStrategy);
        Assert.Equal(BackoffType.Exponential, step.RetryStrategy.BackoffType);
        Assert.Equal(TimeSpan.FromSeconds(5), step.RetryStrategy.BaseInterval);
        Assert.Equal(3, step.RetryStrategy.MaxRetries);
    }

    [Fact]
    public async Task StepOptions_ServiceTask_OwnRetryOnly_FallsBackToCommandTimeout()
    {
        // Arrange - tier 3 sets only the retry strategy; timeout must fall back to the tier-2 default
        var factory = CreateFactory(
            serviceTasks: new FakeServiceTask(
                "signing",
                new ProcessStepOptions
                {
                    RetryStrategy = ProcessStepRetryStrategy.Exponential(
                        baseInterval: TimeSpan.FromSeconds(5),
                        maxRetries: 3,
                        maxDelay: TimeSpan.FromMinutes(1),
                        maxDuration: TimeSpan.FromMinutes(30)
                    ),
                }
            )
        );
        var stateChange = CreateInitialTaskStart(altinnTaskType: "signing");

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert - timeout from tier 2, retry from tier 3, mapped to the wire model
        var step = GetStep(bundle, ExecuteServiceTask.Key);
        Assert.Equal(ExecuteServiceTask.DefaultServiceTaskTimeout, step.Command.MaxExecutionTime);
        Assert.NotNull(step.RetryStrategy);
        Assert.Equal(BackoffType.Exponential, step.RetryStrategy.BackoffType);
        Assert.Equal(TimeSpan.FromSeconds(5), step.RetryStrategy.BaseInterval);
        Assert.Equal(3, step.RetryStrategy.MaxRetries);
        Assert.Equal(TimeSpan.FromMinutes(1), step.RetryStrategy.MaxDelay);
        Assert.Equal(TimeSpan.FromMinutes(30), step.RetryStrategy.MaxDuration);
    }

    [Fact]
    public async Task StepOptions_ServiceTask_WaitBudget_LandsOnTheWireCommand()
    {
        // Arrange - a handler that only widens the wait allowance, leaving the timeout to its tier-2 default
        var factory = CreateFactory(
            serviceTasks: new FakeServiceTask(
                "eformidling",
                new ProcessStepOptions { WaitBudget = TimeSpan.FromDays(7) }
            )
        );
        var stateChange = CreateInitialTaskStart(altinnTaskType: "eformidling");

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            "{}"
        );

        // Assert - the budget reaches the engine, and the untouched timeout keeps its tier-2 default
        var step = GetStep(bundle, ExecuteServiceTask.Key);
        Assert.Equal(TimeSpan.FromDays(7), step.Command.WaitBudget);
        Assert.Equal(ExecuteServiceTask.DefaultServiceTaskTimeout, step.Command.MaxExecutionTime);
    }

    [Fact]
    public async Task StepOptions_NegativeMaxExecutionTime_ThrowsAtEnqueue()
    {
        // Arrange - a misconfigured handler (e.g. arithmetic slip producing a negative timeout)
        var factory = CreateFactory(
            serviceTasks: new FakeServiceTask(
                "signing",
                new ProcessStepOptions { MaxExecutionTime = TimeSpan.FromMinutes(-10) }
            )
        );
        var stateChange = CreateInitialTaskStart(altinnTaskType: "signing");

        // Act + Assert - fails fast with an actionable message instead of poisoning the engine workflow
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            factory.CreateChainInitiating(
                TestInstance,
                stateChange,
                "test-process-next-idempotency-key",
                SignedTestState
            )
        );
        Assert.Contains(nameof(ProcessStepOptions.MaxExecutionTime), ex.Message);
    }

    [Fact]
    public async Task StepOptions_ZeroIntervalRetryWithRetriesEnabled_ThrowsAtEnqueue()
    {
        // Arrange - a bare strategy (Constant, zero interval, unbounded) would hot-loop in the engine
        var factory = CreateFactory(
            serviceTasks: new FakeServiceTask(
                "signing",
                new ProcessStepOptions { RetryStrategy = new ProcessStepRetryStrategy() }
            )
        );
        var stateChange = CreateInitialTaskStart(altinnTaskType: "signing");

        // Act + Assert
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            factory.CreateChainInitiating(
                TestInstance,
                stateChange,
                "test-process-next-idempotency-key",
                SignedTestState
            )
        );
        Assert.Contains(nameof(ProcessStepRetryStrategy.BaseInterval), ex.Message);
    }

    [Fact]
    public async Task StepOptions_RetryStrategyNone_IsAcceptedAndMapped()
    {
        // Arrange - None() is the sanctioned zero-interval strategy (retries disabled)
        var factory = CreateFactory(
            serviceTasks: new FakeServiceTask(
                "signing",
                new ProcessStepOptions { RetryStrategy = ProcessStepRetryStrategy.None() }
            )
        );
        var stateChange = CreateInitialTaskStart(altinnTaskType: "signing");

        // Act
        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        // Assert
        var step = GetStep(bundle, ExecuteServiceTask.Key);
        Assert.NotNull(step.RetryStrategy);
        Assert.Equal(0, step.RetryStrategy.MaxRetries);
    }

    [Theory]
    [MemberData(nameof(HookHandlerTypes))]
    public async Task StepOptions_HookStep_CarriesItsHandlersOptions(Type handlerType)
    {
        var factory = CreateFactory(configureServices: services =>
            AddHookHandler(
                services,
                handlerType,
                stepOptions: new ProcessStepOptions { MaxExecutionTime = TimeSpan.FromMinutes(3) }
            )
        );
        (ProcessStateChange stateChange, string hookKey) = TransitionPlanning(handlerType);

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        Assert.Equal(TimeSpan.FromMinutes(3), GetStep(bundle, hookKey).Command.MaxExecutionTime);
    }

    [Theory]
    [MemberData(nameof(HookHandlerTypes))]
    public async Task StepOptions_HookHandlerWithInvalidOptions_ThrowsAtEnqueue(Type handlerType)
    {
        var factory = CreateFactory(configureServices: services =>
            AddHookHandler(
                services,
                handlerType,
                stepOptions: new ProcessStepOptions { MaxExecutionTime = TimeSpan.FromMinutes(-1) }
            )
        );
        (ProcessStateChange stateChange, _) = TransitionPlanning(handlerType);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            factory.CreateChainInitiating(
                TestInstance,
                stateChange,
                "test-process-next-idempotency-key",
                SignedTestState
            )
        );

        Assert.Contains(nameof(ProcessStepOptions.MaxExecutionTime), exception.Message);
    }

    private sealed class StagedStartTask : IProcessTask
    {
        public string Type => "staged";

        public void DefineStart(PipelineBuilder.Lifecycle pipeline) =>
            pipeline
                .Stage(_ => Task.FromResult(StageResult.Completed()))
                .Stage(
                    _ => Task.FromResult(StageResult.Completed()),
                    new ProcessStepOptions
                    {
                        MaxExecutionTime = TimeSpan.FromMinutes(5),
                        RetryStrategy = ProcessStepRetryStrategy.Exponential(TimeSpan.FromSeconds(2), maxRetries: 7),
                    }
                );
    }

    [Fact]
    public async Task Create_TaskWithStagedStartPipeline_PlansOneStepPerStageWithItsOptions()
    {
        var factory = CreateFactory(configureServices: s => s.AddSingleton<IProcessTask>(new StagedStartTask()));
        var stateChange = CreateTaskToTaskTransition(toAltinnTaskType: "staged");

        var bundle = await factory.CreateChainInitiating(
            TestInstance,
            stateChange,
            "test-process-next-idempotency-key",
            SignedTestState
        );

        List<StepRequest> startSteps = bundle
            .Request.Workflows[0]
            .Steps.Where(step => step.OperationId.StartsWith(StartTask.Key, StringComparison.Ordinal))
            .ToList();
        Assert.Equal(["StartTask: 0", "StartTask: 1"], startSteps.Select(step => step.OperationId));
        Assert.Null(startSteps[0].Command.MaxExecutionTime);
        Assert.Null(startSteps[0].RetryStrategy);
        Assert.Equal(TimeSpan.FromMinutes(5), startSteps[1].Command.MaxExecutionTime);
        Assert.Equal(7, startSteps[1].RetryStrategy?.MaxRetries);
        Assert.All(
            startSteps,
            step => Assert.Equal("Task_2", step.Labels?[ProcessNextRequestFactory.ProcessNextElementLabel])
        );

        // The task being left composes nothing of its own: one stage, at index 0.
        StepRequest endStep = GetStep(bundle, EndTask.Key);
        Assert.Equal($"{EndTask.Key}: 0", endStep.OperationId);
    }
}
