using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.ProcessTasks;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

/// <summary>
/// The relay from the controller's end: the unit tests prove what the saga does, this proves the controller asks for
/// it — after the save on a success, and never on a failure.
/// </summary>
public class WorkflowEngineCallbackControllerMailboxTests : ApiTestBase
{
    private const string Org = "tdd";
    private const string App = "contributer-restriction";
    private const int InstanceOwnerPartyId = 500600;
    private const string ServiceTaskType = "archiving-relay-probe";

    private static readonly Guid _mailboxId = new("018f4e00-0000-7000-8000-0000000000aa");

    /// <summary>
    /// The probe task's external stage is its first item: its send and every receive step carry this index, and the
    /// carried mailbox is keyed on it — the literal <c>"0"</c> in the blobs below.
    /// </summary>
    private const int StageIndex = 0;

    public WorkflowEngineCallbackControllerMailboxTests(ITestOutputHelper outputHelper)
        : base(outputHelper) { }

    /// <summary>One external stage whose send and handlers return whatever the test wants.</summary>
    /// <param name="onTimeout">The stage's timeout handler, or <c>null</c> to compose none.</param>
    /// <param name="trailingStage">
    /// Composes a plain stage after the external stage, so that being done with the replies carries on with that
    /// stage rather than ending the task.
    /// </param>
    private sealed class RelayProbeTask(
        Func<StageContext, ServiceTaskReply, ServiceTaskReplyResult> onReply,
        Func<StageContext, ServiceTaskResult>? onTimeout,
        Func<StageContext, ReplyAddress, ServiceTaskResult>? onSend = null,
        bool trailingStage = false
    ) : IServiceTask
    {
        public string Type => ServiceTaskType;

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline)
        {
            pipeline.ExternalStage(
                SendToRecipient,
                (context, reply) => Task.FromResult(onReply(context, reply)),
                timeout: TimeSpan.FromDays(3),
                onTimeout: onTimeout is null ? null : context => Task.FromResult(onTimeout(context))
            );

            if (trailingStage)
            {
                pipeline.Stage(_ => Task.FromResult(ServiceTaskResult.Completed()));
            }
        }

        /// <summary>A named method, so the stage has the step name a failure reports it by.</summary>
        private Task<ServiceTaskResult> SendToRecipient(StageContext context, ReplyAddress address) =>
            Task.FromResult(onSend is null ? ServiceTaskResult.Completed() : onSend(context, address));
    }

    /// <summary>An action pipeline of a user task type, composed by the test.</summary>
    private sealed class ActionPipelineProbeTask(Action<PipelineBuilder.ServiceTask> definePipeline)
        : IActionPipelineTask
    {
        public string Type => ServiceTaskType;

        public string StartAction => ActionPipelineAction;

        public void DefineActionPipeline(PipelineBuilder.ServiceTask pipeline) => definePipeline(pipeline);

        public ValidationIssue ProcessNextRefusal(string taskId) =>
            new() { Code = "ProbeNotFinished", Severity = ValidationIssueSeverity.Error };
    }

    private const string ActionPipelineAction = "probe";

    /// <summary>Every engine call the callback makes, in the order it made them.</summary>
    private sealed class CallRecorder
    {
        public List<string> Calls { get; } = [];

        public List<string?> EnqueueKeys { get; } = [];

        public List<WorkflowEnqueueRequest> EnqueueRequests { get; } = [];

        public List<Guid> Closed { get; } = [];

        public List<string> AfterWorkflowState { get; } = [];

        public List<string?> AfterWorkflowActions { get; } = [];
    }

    /// <summary>
    /// The engine as the relay sees it. Standalone rather than a decorator: the only calls this callback path makes
    /// are the two the saga makes, and every other member is a loud "the callback did something it should not".
    /// </summary>
    private sealed class RecordingClient(CallRecorder recorder, Exception? throwOnEnqueue = null)
        : IWorkflowEngineClient
    {
        public Task<WorkflowEnqueueResponse.Accepted> EnqueueWorkflows(
            string ns,
            string idempotencyKey,
            string? collectionKey,
            WorkflowEnqueueRequest request,
            CancellationToken cancellationToken = default
        )
        {
            recorder.Calls.Add("enqueue");
            if (throwOnEnqueue is not null)
            {
                throw throwOnEnqueue;
            }

            recorder.EnqueueKeys.Add(idempotencyKey);
            recorder.EnqueueRequests.Add(request);
            return Task.FromResult(
                new WorkflowEnqueueResponse.Accepted
                {
                    Workflows = [new WorkflowResult { DatabaseId = Guid.NewGuid(), Namespace = ns }],
                }
            );
        }

        public Task<MailboxResponse?> GetMailbox(
            string ns,
            Guid mailboxId,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<MailboxResponse?> CloseMailbox(
            string ns,
            Guid mailboxId,
            CancellationToken cancellationToken = default
        )
        {
            recorder.Calls.Add("close");
            recorder.Closed.Add(mailboxId);
            return Task.FromResult<MailboxResponse?>(null);
        }

        public Task<MailboxDeliveryResult> DeliverToMailbox(
            string ns,
            Guid mailboxId,
            MailboxDeliveryRequest request,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<WorkflowStatusResponse?> GetWorkflow(
            string ns,
            Guid workflowId,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<WorkflowCollectionDetailResponse?> GetCollection(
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
        ) => throw new NotSupportedException();

        public Task<CancelWorkflowResponse> CancelWorkflow(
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
    }

    private sealed record CallbackOutcome(
        HttpStatusCode Status,
        WorkflowCallbackState? Returned,
        CallRecorder Recorder,
        Guid StepId,
        string Body
    );

    /// <summary>
    /// Drives one receive step's callback: a reply or the closed signal, as <paramref name="mailbox"/> says. The
    /// reply handler defaults to one that fails loudly rather than answering plausibly. The mailbox is built from the
    /// services of the host that receives the callback.
    /// </summary>
    private Task<CallbackOutcome> RunReceiveCallback(
        Func<IServiceProvider, AppCallbackMailbox> mailbox,
        Func<StageContext, ServiceTaskReply, ServiceTaskReplyResult>? onReply = null,
        Func<StageContext, ServiceTaskResult>? onTimeout = null,
        bool trailingStage = false
    ) => RunCallback(mailbox, onReply, onTimeout, onSend: null, trailingStage: trailingStage);

    /// <summary>
    /// Drives the send's own callback: the last step of the stage's first workflow. It carries the same item index
    /// as a receive step; only the missing mailbox receipt makes it the send.
    /// </summary>
    private Task<CallbackOutcome> RunSendCallback(
        Func<StageContext, ReplyAddress, ServiceTaskResult> onSend,
        bool trailingStage = false
    ) => RunCallback(mailbox: null, onReply: null, onTimeout: null, onSend, trailingStage: trailingStage);

    private async Task<CallbackOutcome> RunCallback(
        Func<IServiceProvider, AppCallbackMailbox>? mailbox,
        Func<StageContext, ServiceTaskReply, ServiceTaskReplyResult>? onReply,
        Func<StageContext, ServiceTaskResult>? onTimeout,
        Func<StageContext, ReplyAddress, ServiceTaskResult>? onSend,
        Exception? engineThrowsOnEnqueue = null,
        CallRecorder? recorder = null,
        bool trailingStage = false,
        IActionPipelineTask? actionPipelineTask = null,
        bool carriesMailbox = true
    )
    {
        var instanceGuid = Guid.NewGuid();
        recorder ??= new CallRecorder();
        var stepId = Guid.NewGuid();

        using HttpClient client = GetRootedClient(
            Org,
            App,
            configureServices: services =>
            {
                if (actionPipelineTask is not null)
                {
                    services.AddSingleton<IProcessTask>(actionPipelineTask);
                }
                else
                {
                    services.AddSingleton<IServiceTask>(
                        new RelayProbeTask(
                            onReply ?? ((_, _) => throw new InvalidOperationException("Unexpected reply handler")),
                            onTimeout,
                            onSend,
                            trailingStage
                        )
                    );
                }

                services.AddSingleton<IWorkflowEngineClient>(new RecordingClient(recorder, engineThrowsOnEnqueue));

                var processEngine = new Mock<IProcessEngine>();
                processEngine
                    .Setup(x =>
                        x.EnqueueProcessNext(
                            It.IsAny<IInstanceDataAccessor>(),
                            It.IsAny<Actor>(),
                            It.IsAny<Guid>(),
                            It.IsAny<string>(),
                            It.IsAny<string>(),
                            It.IsAny<DateTimeOffset>(),
                            It.IsAny<string?>(),
                            It.IsAny<string?>(),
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
                        string?,
                        CancellationToken
                    >(
                        (_, _, _, _, state, _, action, idempotencyKey, _) =>
                        {
                            recorder.Calls.Add("after-workflow");
                            recorder.EnqueueKeys.Add(idempotencyKey);
                            recorder.AfterWorkflowState.Add(state);
                            recorder.AfterWorkflowActions.Add(action);
                        }
                    )
                    .Returns(Task.CompletedTask);
                services.AddSingleton(processEngine.Object);
            }
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Services.GenerateCallbackToken(instanceGuid, commandKeys: [ExecuteServiceTask.Key])
        );
        client.DefaultRequestHeaders.Add("Collection-Key", instanceGuid.ToString());
        var signer = Services.GetRequiredService<WorkflowStateSigner>();

        var incoming = new WorkflowCallbackState
        {
            Instance = CreateInstance(instanceGuid),
            InstanceVersion = 9,
            ProcessStateVersion = 4,
            FormData = [],
            Mailboxes = carriesMailbox
                ? new Dictionary<string, CarriedMailbox>
                {
                    ["0"] = new CarriedMailbox
                    {
                        Id = _mailboxId,
                        Deadline = new DateTimeOffset(2026, 8, 30, 12, 0, 0, TimeSpan.Zero),
                    },
                }
                : null,
        };
        var payload = new AppCallbackPayload
        {
            CommandKey = ExecuteServiceTask.Key,
            Actor = new Actor { Language = "nb" },
            ExecutionReferenceTime = DateTimeOffset.UnixEpoch,
            WorkflowId = Guid.NewGuid(),
            StepId = stepId,
            Mailbox = mailbox?.Invoke(Services),
            Payload = CommandPayloadSerializer.Serialize(
                new ExecuteServiceTaskPayload(ServiceTaskType, ItemIndex: StageIndex, actionPipelineTask?.StartAction)
            ),
            State = signer.Sign(JsonSerializer.Serialize(incoming), SigningDomain.CallbackState),
        };

        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await client.PostAsync(
            $"{Org}/{App}/instances/{InstanceOwnerPartyId}/{instanceGuid}/workflow-engine-callbacks/{ExecuteServiceTask.Key}",
            content
        );

        string body = await response.Content.ReadAsStringAsync();
        WorkflowCallbackState? returned = null;
        if (response.StatusCode == HttpStatusCode.OK)
        {
            var callbackResponse = JsonSerializer.Deserialize<AppCallbackResponse>(body, JsonSerializerOptions);
            Assert.NotNull(callbackResponse?.State);
            returned = JsonSerializer.Deserialize<WorkflowCallbackState>(
                signer.Verify(callbackResponse.State, SigningDomain.CallbackState)
            );
        }

        return new CallbackOutcome(response.StatusCode, returned, recorder, stepId, body);
    }

    private static Instance CreateInstance(Guid instanceGuid) =>
        new()
        {
            Id = $"{InstanceOwnerPartyId}/{instanceGuid}",
            AppId = $"{Org}/{App}",
            Org = Org,
            InstanceOwner = new InstanceOwner { PartyId = InstanceOwnerPartyId.ToString() },
            Data = [],
            Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = "Task_1" } },
        };

    /// <summary>
    /// A delivered message, sealed with the host's own callback code exactly as
    /// <see cref="IServiceTaskReplyForwarder"/> seals one. An unsealed payload never reaches the handler, so a
    /// relay test that hand-wrote one would only be testing the refusal.
    /// </summary>
    private static AppCallbackMailbox Delivered(IServiceProvider services)
    {
        const string key = "fiks-message-1";
        return new AppCallbackMailbox
        {
            Id = _mailboxId,
            Seq = 0,
            Delivery = new AppCallbackMailboxDelivery
            {
                IdempotencyKey = key,
                Payload = services
                    .GetRequiredService<MailboxDeliveryEnvelope>()
                    .Wrap("<receipt/>", _mailboxId, PipelineId.ServiceTask(ServiceTaskType), key, sender: null),
                AcceptedAt = DateTimeOffset.UnixEpoch,
            },
        };
    }

    private static AppCallbackMailbox Closed(IServiceProvider _) =>
        new()
        {
            Id = _mailboxId,
            Seq = 1,
            DisposedReason = MailboxDisposedReason.Deadline,
        };

    [Fact]
    public void TheForwarder_ResolvesFromTheRealContainer()
    {
        // Taken through the step's one public entry point: every other test constructs the forwarder directly,
        // so nothing else would notice a missing registration or an unreachable dependency.
        using HttpClient client = GetRootedClient(Org, App);
        using IServiceScope scope = Services.CreateScope();

        var forwarder = scope.ServiceProvider.GetService<IServiceTaskReplyForwarder>();

        Assert.IsType<ServiceTaskReplyForwarder>(forwarder);
        Assert.NotSame(forwarder, scope.ServiceProvider.GetRequiredService<IServiceTaskReplyForwarder>());
    }

    [Fact]
    public void TheRelayResolvesFromTheRealContainer()
    {
        // Every test below substitutes the process engine, so this proves the shipped registration can actually
        // be built — the relay sits in a graph a future edit could make circular.
        using HttpClient client = GetRootedClient(Org, App);
        Assert.NotNull(client);

        Assert.NotNull(Services.GetRequiredService<ServiceTaskRelay>());
    }

    // ---------------------------------------------------------------------------------------------
    // The send's own callback: the last step of the external stage's first workflow.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task SendCompletes_EnqueuesTheFirstReceiverFromItsOwnCallback()
    {
        CallbackOutcome outcome = await RunSendCallback((_, _) => ServiceTaskResult.Completed());

        Assert.Equal(HttpStatusCode.OK, outcome.Status);
        Assert.Equal(["enqueue"], outcome.Recorder.Calls);
        Assert.Empty(outcome.Recorder.Closed);
        Assert.Equal(outcome.StepId.ToString(), Assert.Single(outcome.Recorder.EnqueueKeys));

        // Parked on the mailbox the carry held for the stage, on the state this callback published, and running
        // the same item as the send: the receipt, not the index, is what makes it a receive step.
        WorkflowRequest receiver = Assert.Single(Assert.Single(outcome.Recorder.EnqueueRequests).Workflows);
        Assert.Equal(_mailboxId, receiver.Mailbox?.Id);
        Assert.True(receiver.IsHead);
        Assert.True(receiver.DependsOnHeads);
        Assert.Equal($"{ExecuteServiceTask.Key}: {StageIndex}", Assert.Single(receiver.Steps).OperationId);

        // The replies are still to come: the mailbox keeps traveling.
        Assert.NotNull(outcome.Returned?.Mailboxes);
        Assert.Equal(_mailboxId, Assert.Contains("0", outcome.Returned.Mailboxes).Id);
    }

    /// <summary>
    /// A stage composed after the external stage changes nothing about the send: it waits for replies, and the
    /// stage after it runs only once the reply handler is done.
    /// </summary>
    [Fact]
    public async Task SendCompletes_WithAStageAfterIt_StillEnqueuesTheFirstReceiver()
    {
        CallbackOutcome outcome = await RunSendCallback((_, _) => ServiceTaskResult.Completed(), trailingStage: true);

        Assert.Equal(HttpStatusCode.OK, outcome.Status);
        Assert.Equal(["enqueue"], outcome.Recorder.Calls);
        WorkflowRequest receiver = Assert.Single(Assert.Single(outcome.Recorder.EnqueueRequests).Workflows);
        Assert.Equal(_mailboxId, receiver.Mailbox?.Id);
        Assert.Equal($"{ExecuteServiceTask.Key}: {StageIndex}", Assert.Single(receiver.Steps).OperationId);
        Assert.NotNull(outcome.Returned?.Mailboxes);
        Assert.Equal(_mailboxId, Assert.Contains("0", outcome.Returned.Mailboxes).Id);
    }

    [Fact]
    public async Task SendEndsTheTask_ClosesTheMailboxBeforeTheAfterWorkflow_AndEnqueuesNoReceiver()
    {
        CallbackOutcome outcome = await RunSendCallback((_, _) => ServiceTaskResult.EndTask(action: "reject"));

        Assert.Equal(HttpStatusCode.OK, outcome.Status);
        Assert.Equal(["close", "after-workflow"], outcome.Recorder.Calls);
        Assert.Equal(_mailboxId, Assert.Single(outcome.Recorder.Closed));
        Assert.Empty(outcome.Recorder.EnqueueRequests);
        Assert.Equal("reject", Assert.Single(outcome.Recorder.AfterWorkflowActions));
        Assert.Equal(outcome.StepId.ToString(), Assert.Single(outcome.Recorder.EnqueueKeys));

        // The blob it published carries no mailbox it just closed.
        Assert.NotNull(outcome.Returned);
        Assert.Null(outcome.Returned.Mailboxes);
    }

    /// <summary>
    /// Ending the task from the send skips the items composed after it: the mailbox closes, the process advances,
    /// and no continuation is enqueued.
    /// </summary>
    [Fact]
    public async Task SendEndsTheTask_WithAStageAfterIt_ClosesTheMailboxAndStartsNoContinuation()
    {
        CallbackOutcome outcome = await RunSendCallback(
            (_, _) => ServiceTaskResult.EndTask(action: "confirm"),
            trailingStage: true
        );

        Assert.Equal(HttpStatusCode.OK, outcome.Status);
        Assert.Equal(["close", "after-workflow"], outcome.Recorder.Calls);
        Assert.Equal(_mailboxId, Assert.Single(outcome.Recorder.Closed));
        Assert.Empty(outcome.Recorder.EnqueueRequests);
        Assert.Equal("confirm", Assert.Single(outcome.Recorder.AfterWorkflowActions));
        Assert.NotNull(outcome.Returned);
        Assert.Null(outcome.Returned.Mailboxes);
    }

    /// <summary>
    /// A failure never closes the reply address: a resumed send publishes the same one, and replies that arrived
    /// meanwhile wait.
    /// </summary>
    [Fact]
    public async Task SendFailsPermanently_ClosesNothingAndFailsTheCallback()
    {
        CallbackOutcome outcome = await RunSendCallback(
            (_, _) => ServiceTaskResult.FailedPermanent("the recipient's credentials were refused")
        );

        Assert.Equal(HttpStatusCode.UnprocessableEntity, outcome.Status);
        Assert.Empty(outcome.Recorder.Calls);
    }

    /// <summary>
    /// The relay runs inside the callback, after the save: a throw from its tail must reach the engine as a
    /// retryable failure (5xx) — never a swallowed success, which would settle the send's workflow with no receiver
    /// listening on the published address, and never a non-retryable 4xx, since the enqueue is
    /// idempotency-keyed and a replay of the whole step is the designed recovery. The controller has no
    /// catch on this path and the app pipeline no exception handler, so the pin here is the exception
    /// escaping unswallowed — the TestServer hands it to the test client where real hosting renders the
    /// plain 500 the engine retries on.
    /// </summary>
    [Fact]
    public async Task AThrowFromTheRelayTail_FailsTheCallbackRetryably()
    {
        var recorder = new CallRecorder();

        HttpRequestException thrown = await Assert.ThrowsAsync<HttpRequestException>(() =>
            RunCallback(
                mailbox: null,
                onReply: null,
                onTimeout: null,
                onSend: (_, _) => ServiceTaskResult.Completed(),
                engineThrowsOnEnqueue: new HttpRequestException("engine unreachable"),
                recorder: recorder
            )
        );

        Assert.Equal("engine unreachable", thrown.Message);
        // The enqueue was attempted and nothing else happened: no close, no after-workflow.
        Assert.Equal(["enqueue"], recorder.Calls);
        Assert.Empty(recorder.Closed);
        Assert.Empty(recorder.AfterWorkflowState);
    }

    // ---------------------------------------------------------------------------------------------
    // A receive step's callback: one reply, or the closed signal.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheReplyHandlerIsHandedTheReply()
    {
        ServiceTaskReply? seen = null;
        await RunReceiveCallback(
            Delivered,
            onReply: (_, reply) =>
            {
                seen = reply;
                return ServiceTaskReplyResult.Completed();
            }
        );

        Assert.NotNull(seen);
        Assert.Equal("<receipt/>", seen.Payload);
        Assert.Equal("fiks-message-1", seen.IdempotencyKey);
    }

    [Fact]
    public async Task ReplyCompletesTheLastItem_ClosesTheMailboxThenStartsTheAfterWorkflow()
    {
        CallbackOutcome outcome = await RunReceiveCallback(
            Delivered,
            onReply: (_, _) => ServiceTaskReplyResult.Completed()
        );

        Assert.Equal(HttpStatusCode.OK, outcome.Status);
        Assert.Equal(["close", "after-workflow"], outcome.Recorder.Calls);
        Assert.Equal(_mailboxId, Assert.Single(outcome.Recorder.Closed));
        Assert.Equal(outcome.StepId.ToString(), Assert.Single(outcome.Recorder.EnqueueKeys));
        // Done with the replies after the last item: the task ends with the default flow.
        Assert.Null(Assert.Single(outcome.Recorder.AfterWorkflowActions));
    }

    [Fact]
    public async Task ReplyCompletesTheLastItem_StartsTheAfterWorkflowOnTheBlobItJustPublished()
    {
        CallbackOutcome outcome = await RunReceiveCallback(
            Delivered,
            onReply: (_, _) => ServiceTaskReplyResult.Completed()
        );

        Assert.NotNull(outcome.Returned);
        Assert.Null(outcome.Returned.Mailboxes);

        string afterWorkflowState = Assert.Single(outcome.Recorder.AfterWorkflowState);
        var signer = Services.GetRequiredService<WorkflowStateSigner>();
        var carried = JsonSerializer.Deserialize<WorkflowCallbackState>(
            signer.Verify(afterWorkflowState, SigningDomain.CallbackState)
        );
        Assert.NotNull(carried);
        Assert.Null(carried.Mailboxes);
    }

    /// <summary>
    /// Done with the replies, with a stage composed after the external stage: the mailbox closes before that stage's
    /// workflow is enqueued, and neither the published blob nor the one that workflow starts from carries it.
    /// </summary>
    [Fact]
    public async Task ReplyCompletes_WithAStageAfterIt_ClosesTheMailboxThenEnqueuesThatStage()
    {
        CallbackOutcome outcome = await RunReceiveCallback(
            Delivered,
            onReply: (_, _) => ServiceTaskReplyResult.Completed(),
            trailingStage: true
        );

        Assert.Equal(HttpStatusCode.OK, outcome.Status);
        Assert.Equal(["close", "enqueue"], outcome.Recorder.Calls);
        Assert.Equal(_mailboxId, Assert.Single(outcome.Recorder.Closed));
        Assert.Equal(outcome.StepId.ToString(), Assert.Single(outcome.Recorder.EnqueueKeys));
        Assert.Empty(outcome.Recorder.AfterWorkflowState);

        WorkflowRequest continuation = Assert.Single(Assert.Single(outcome.Recorder.EnqueueRequests).Workflows);
        Assert.Null(continuation.Mailbox);
        Assert.True(continuation.IsHead);
        Assert.True(continuation.DependsOnHeads);
        Assert.Equal($"{ExecuteServiceTask.Key}: {StageIndex + 1}", Assert.Single(continuation.Steps).OperationId);

        Assert.NotNull(outcome.Returned);
        Assert.Null(outcome.Returned.Mailboxes);
        Assert.NotNull(continuation.State);
        var signer = Services.GetRequiredService<WorkflowStateSigner>();
        var carried = JsonSerializer.Deserialize<WorkflowCallbackState>(
            signer.Verify(continuation.State, SigningDomain.CallbackState)
        );
        Assert.NotNull(carried);
        Assert.Null(carried.Mailboxes);
    }

    /// <summary>
    /// Ending the task from a reply handler skips the stage composed after it: the mailbox closes and the process
    /// advances with the handler's action.
    /// </summary>
    [Fact]
    public async Task ReplyEndsTheTask_WithAStageAfterIt_ClosesTheMailboxAndStartsTheAfterWorkflowWithItsAction()
    {
        CallbackOutcome outcome = await RunReceiveCallback(
            Delivered,
            onReply: (_, _) => ServiceTaskReplyResult.EndTask(action: "reject"),
            trailingStage: true
        );

        Assert.Equal(HttpStatusCode.OK, outcome.Status);
        Assert.Equal(["close", "after-workflow"], outcome.Recorder.Calls);
        Assert.Equal(_mailboxId, Assert.Single(outcome.Recorder.Closed));
        Assert.Empty(outcome.Recorder.EnqueueRequests);
        Assert.Equal("reject", Assert.Single(outcome.Recorder.AfterWorkflowActions));
        Assert.NotNull(outcome.Returned);
        Assert.Null(outcome.Returned.Mailboxes);
    }

    [Fact]
    public async Task ActionPipelineRelease_FromTheTimeoutHandler_ClosesTheMailboxBeforeTheReleaseWorkflow()
    {
        var task = new ActionPipelineProbeTask(builder =>
            builder.ExternalStage(
                (_, _) => Task.FromResult(ServiceTaskResult.Completed()),
                (_, _) => Task.FromResult<ServiceTaskReplyResult>(ActionPipelineResult.Release()),
                timeout: TimeSpan.FromDays(1),
                onTimeout: _ => Task.FromResult(ActionPipelineResult.Release())
            )
        );

        CallbackOutcome outcome = await RunCallback(
            Closed,
            onReply: null,
            onTimeout: null,
            onSend: null,
            actionPipelineTask: task
        );

        Assert.Equal(HttpStatusCode.OK, outcome.Status);
        Assert.Equal(["close", "enqueue"], outcome.Recorder.Calls);
        Assert.Equal(outcome.StepId.ToString(), Assert.Single(outcome.Recorder.EnqueueKeys));
        WorkflowRequest release = Assert.Single(Assert.Single(outcome.Recorder.EnqueueRequests).Workflows);
        Assert.Equal(ReleaseProcessingStatus.Key, Assert.Single(release.Steps).OperationId);
    }

    [Fact]
    public async Task ActionPipelineRelease_FromAStage_EnqueuesTheReleaseWorkflowFromTheController()
    {
        var task = new ActionPipelineProbeTask(builder =>
            builder.Stage(_ => Task.FromResult(ActionPipelineResult.Release()))
        );

        CallbackOutcome outcome = await RunCallback(
            mailbox: null,
            onReply: null,
            onTimeout: null,
            onSend: null,
            actionPipelineTask: task,
            carriesMailbox: false
        );

        Assert.Equal(HttpStatusCode.OK, outcome.Status);
        Assert.Equal(["enqueue"], outcome.Recorder.Calls);
        Assert.Equal(outcome.StepId.ToString(), Assert.Single(outcome.Recorder.EnqueueKeys));
        WorkflowRequest release = Assert.Single(Assert.Single(outcome.Recorder.EnqueueRequests).Workflows);
        Assert.Equal(ReleaseProcessingStatus.Key, Assert.Single(release.Steps).OperationId);
    }

    [Fact]
    public async Task AwaitNextReply_EnqueuesTheSuccessorAndKeepsTheMailboxOpenAndCarried()
    {
        CallbackOutcome outcome = await RunReceiveCallback(
            Delivered,
            onReply: (_, _) => ServiceTaskReplyResult.AwaitNextReply()
        );

        Assert.Equal(HttpStatusCode.OK, outcome.Status);
        Assert.Equal(["enqueue"], outcome.Recorder.Calls);
        Assert.Empty(outcome.Recorder.Closed);
        Assert.Equal(outcome.StepId.ToString(), Assert.Single(outcome.Recorder.EnqueueKeys));

        WorkflowRequest successor = Assert.Single(Assert.Single(outcome.Recorder.EnqueueRequests).Workflows);
        Assert.Equal(_mailboxId, successor.Mailbox?.Id);
        Assert.Equal($"{ExecuteServiceTask.Key}: {StageIndex}", Assert.Single(successor.Steps).OperationId);

        Assert.NotNull(outcome.Returned?.Mailboxes);
        Assert.Equal(_mailboxId, Assert.Contains("0", outcome.Returned.Mailboxes).Id);
    }

    /// <summary>
    /// A failure never closes the reply address, so a resume runs the handler on the same reply, and the replies
    /// behind it wait.
    /// </summary>
    [Fact]
    public async Task ReplyHandlerFailsPermanently_ClosesNothingAndStillFailsTheCallback()
    {
        CallbackOutcome outcome = await RunReceiveCallback(
            Delivered,
            onReply: (_, _) => ServiceTaskReplyResult.FailedPermanent("the receipt could not be read")
        );

        Assert.Equal(HttpStatusCode.UnprocessableEntity, outcome.Status);
        Assert.Empty(outcome.Recorder.Calls);
    }

    [Fact]
    public async Task RetryableFailure_StartsNoSaga()
    {
        CallbackOutcome outcome = await RunReceiveCallback(
            Delivered,
            onReply: (_, _) => ServiceTaskReplyResult.FailedRetryable("the archive is down")
        );

        Assert.Equal(HttpStatusCode.InternalServerError, outcome.Status);
        Assert.Empty(outcome.Recorder.Calls);
    }

    [Fact]
    public async Task TheClosedSignal_RunsTheTimeoutHandler_WhoseCompletionCarriesOn()
    {
        bool timeoutHandled = false;
        CallbackOutcome outcome = await RunReceiveCallback(
            Closed,
            onTimeout: _ =>
            {
                timeoutHandled = true;
                return ServiceTaskResult.Completed();
            }
        );

        Assert.True(timeoutHandled);
        Assert.Equal(HttpStatusCode.OK, outcome.Status);
        Assert.Equal(["close", "after-workflow"], outcome.Recorder.Calls);
        Assert.Null(Assert.Single(outcome.Recorder.AfterWorkflowActions));
        Assert.NotNull(outcome.Returned);
        Assert.Null(outcome.Returned.Mailboxes);
    }

    [Fact]
    public async Task TheClosedSignal_WithoutATimeoutHandler_FailsTheCallbackPermanently()
    {
        CallbackOutcome outcome = await RunReceiveCallback(Closed, onTimeout: null);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, outcome.Status);
        Assert.Empty(outcome.Recorder.Calls);
        using JsonDocument problem = JsonDocument.Parse(outcome.Body);
        Assert.Equal("ServiceTaskReplyTimedOut", problem.RootElement.GetProperty("title").GetString());
        string? detail = problem.RootElement.GetProperty("detail").GetString();
        Assert.NotNull(detail);
        Assert.Contains("'Send to recipient'", detail);
        Assert.Contains("3.00:00:00", detail);
    }
}
