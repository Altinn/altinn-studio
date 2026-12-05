using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Altinn.App.Api.Controllers;
using Altinn.App.Api.Tests.Data;
using Altinn.App.Api.Tests.Mocks;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Moq;
using Xunit;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

/// <summary>
/// Steps of a service task through the real callback: which of them save a result, and one step run more than once,
/// with a handler that decides differently on another run. Every run must go on from the result Storage committed
/// first: one continuation in the engine, started on the data Storage has. Each run records its number in the
/// instance's data values, so Storage and every published state show which run's data they hold.
/// </summary>
public class WorkflowEngineCallbackControllerStepRerunTests : ApiTestBase
{
    private const string Org = "tdd";
    private const string App = "contributer-restriction";
    private const int InstanceOwnerPartyId = 500600;
    private const string ServiceTaskType = "step-rerun-probe";
    private const string RunKey = "run";
    private const string FileDataType = "specificFileType";
    private const string FileContentType = "application/json";

    /// <summary>The external stage's index, which its send and its reply and timeout handlers share.</summary>
    private const int SendIndex = 0;
    private const int MiddleIndex = 1;
    private const int LastIndex = 2;
    private const int SingleStageIndex = 0;

    private static readonly Guid _mailboxId = new("018f4e00-0000-7000-8000-0000000000aa");

    private readonly Guid _instanceGuid = Guid.NewGuid();
    private readonly Guid _workflowId = Guid.NewGuid();
    private readonly Guid _stepId = Guid.NewGuid();
    private readonly RecordingEngine _engine = new();
    private HttpClient? _client;
    private string? _incomingState;
    private bool _mailboxCarried;

    public WorkflowEngineCallbackControllerStepRerunTests(ITestOutputHelper outputHelper)
        : base(outputHelper) { }

    public override async Task DisposeAsync()
    {
        try
        {
            _client?.Dispose();
            TestData.DeleteInstanceAndData(Org, App, InstanceOwnerPartyId, _instanceGuid);
        }
        finally
        {
            await base.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LostAnswer_ReplyHandlerThatWaitsThenGoesOn_TheSecondRunWaitsToo(bool secondRunEndsTheTask)
    {
        var task = new ScriptedTask();
        task.Replies("1", ServiceTaskReplyResult.AwaitNextReply());
        task.Replies(
            "2",
            secondRunEndsTheTask ? ServiceTaskReplyResult.EndTask("confirm") : ServiceTaskReplyResult.Completed()
        );
        await Start(task);

        RunOutcome first = await RunStep(SendIndex);
        RunOutcome second = await RunStep(SendIndex);

        await AssertAgreement(storedRun: "1", Receiver(), mailboxClosed: false, first, second);
    }

    [Fact]
    public async Task LostAnswer_ReplyHandlerThatEndsTheTaskThenWaits_TheSecondRunEndsTheTaskToo()
    {
        var task = new ScriptedTask();
        // The first run changes no data, so its save carries the result alone.
        task.Replies(run: null, ServiceTaskReplyResult.EndTask("confirm"));
        task.Replies("2", ServiceTaskReplyResult.AwaitNextReply());
        await Start(task);

        RunOutcome first = await RunStep(SendIndex);
        RunOutcome second = await RunStep(SendIndex);

        await AssertAgreement(storedRun: null, AfterWorkflow("confirm"), mailboxClosed: true, first, second);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LostAnswer_Send_TheSecondRunGoesOnAsTheFirstDid(bool endTaskFirst)
    {
        var task = new ScriptedTask();
        task.Sends("1", endTaskFirst ? ServiceTaskResult.EndTask("reject") : ServiceTaskResult.Completed());
        task.Sends("2", endTaskFirst ? ServiceTaskResult.Completed() : ServiceTaskResult.EndTask("reject"));
        await Start(task);

        RunOutcome first = await RunStep(SendIndex, delivered: false);
        RunOutcome second = await RunStep(SendIndex, delivered: false);

        await AssertAgreement(
            storedRun: "1",
            endTaskFirst ? AfterWorkflow("reject") : FirstReceiver(),
            mailboxClosed: endTaskFirst,
            first,
            second
        );
    }

    [Fact]
    public async Task LostAnswer_StageInTheMiddleOfAPipeline_TheSecondRunKeepsTheFirstRunsData()
    {
        var task = new ScriptedTask();
        task.Stages("1", ServiceTaskResult.Completed());
        task.Stages("2", ServiceTaskResult.EndTask("reject"));
        await Start(task);

        RunOutcome first = await RunStep(MiddleIndex, delivered: false);
        RunOutcome second = await RunStep(MiddleIndex, delivered: false);

        await AssertAgreement(storedRun: "1", Continuation(LastIndex), mailboxClosed: false, first, second);
    }

    [Fact]
    public async Task LostAnswer_StageWhoseSecondRunWritesNothing_GoesOnWithTheFirstRunsDataAndTheNextStepSaves()
    {
        var task = new ScriptedTask();
        task.Stages("1", ServiceTaskResult.Completed());
        task.Stages(run: null, ServiceTaskResult.Completed());
        task.Last.Enqueue(Decides("next", ServiceTaskResult.EndTask("confirm")));
        await Start(task);

        RunOutcome first = await RunStep(MiddleIndex, delivered: false);
        RunOutcome second = await RunStep(MiddleIndex, delivered: false);
        EngineEntry continuation = Assert.Single(_engine.Entries);
        Assert.Equal(Continuation(LastIndex), continuation with { State = "" });
        _incomingState = continuation.State;
        RunOutcome next = await RunStep(LastIndex, delivered: false, stepId: Guid.NewGuid());

        Assert.All([first, second], run => Assert.Equal("1", run.Returned!.Instance.DataValues?[RunKey]));
        Assert.Equal(HttpStatusCode.OK, next.Status);
        Assert.Equal("next", (await ReadStoredInstance()).DataValues?.GetValueOrDefault(RunKey));
    }

    [Fact]
    public async Task EnqueueFailedAfterTheSave_TheSecondRunEnqueuesWhatTheFirstDecided()
    {
        var task = new ScriptedTask();
        task.Replies("1", ServiceTaskReplyResult.AwaitNextReply());
        task.Replies("2", ServiceTaskReplyResult.EndTask("confirm"));
        await Start(task);
        _engine.FailNextEnqueue = true;

        // The test server hands the relay's exception to the client, where real hosting answers the engine a 500.
        await Assert.ThrowsAsync<HttpRequestException>(() => RunStep(SendIndex));
        Assert.Empty(_engine.Entries);
        RunOutcome second = await RunStep(SendIndex);

        await AssertAgreement(storedRun: "1", Receiver(), mailboxClosed: false, second);
    }

    /// <summary>
    /// Both runs are in their handlers before either saves, as when the engine runs a step again while the first run
    /// still holds the app, and their saves reach Storage together. Storage's lock on the instance lets one of them
    /// commit and makes the other a replay.
    /// </summary>
    [Fact]
    public async Task OverlappingRuns_WhoseSavesRace_BothGoOnFromTheRunThatCommitted()
    {
        var task = new ScriptedTask();
        task.Replies("A", ServiceTaskReplyResult.AwaitNextReply());
        task.Replies("B", ServiceTaskReplyResult.EndTask("confirm"));
        await Start(task);
        Services.GetRequiredService<ApiTestStorageMetadata>().GatherMutations(2);

        RunOutcome[] outcomes = await Task.WhenAll(RunStep(SendIndex), RunStep(SendIndex))
            .WaitAsync(TimeSpan.FromSeconds(20));

        bool waitCommitted = (await ReadStoredInstance()).DataValues?.GetValueOrDefault(RunKey) == "A";
        await AssertAgreement(
            storedRun: waitCommitted ? "A" : "B",
            waitCommitted ? Receiver() : AfterWorkflow("confirm"),
            mailboxClosed: !waitCommitted,
            outcomes
        );
    }

    [Fact]
    public async Task ReplayWithoutAStoredResult_FailsTheStepPermanentlyAndStartsNothing()
    {
        var task = new ScriptedTask();
        task.Replies("2", ServiceTaskReplyResult.EndTask("confirm"));
        await Start(task);
        await CommitAsAnotherRun(callerResult: null);

        RunOutcome run = await RunStep(SendIndex);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, run.Status);
        Assert.Equal("ServiceTaskCommittedResultMissing", ProblemTitle(run));
        Assert.Empty(_engine.Entries);
        Assert.Empty(_engine.Closed);
        Assert.Equal("other", (await ReadStoredInstance()).DataValues?.GetValueOrDefault(RunKey));
    }

    [Theory]
    [InlineData("""{"kind":"release"}""")]
    [InlineData("""{"kind":"endTask","action":"confirm","release":true}""")]
    public async Task ReplayWithACommittedResultThisVersionCannotRead_FailsTheStepRetryablyAndStartsNothing(
        string committedResult
    )
    {
        var task = new ScriptedTask();
        task.Replies("2", ServiceTaskReplyResult.EndTask("confirm"));
        await Start(task);
        await CommitAsAnotherRun(committedResult);

        RunOutcome run = await RunStep(SendIndex);

        Assert.Equal(HttpStatusCode.InternalServerError, run.Status);
        Assert.Equal("ServiceTaskCommittedResultUnreadable", ProblemTitle(run));
        Assert.Empty(_engine.Entries);
        Assert.Empty(_engine.Closed);
        Assert.Equal("other", (await ReadStoredInstance()).DataValues?.GetValueOrDefault(RunKey));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PermanentFailure_SendsNoSaveAndStartsNothing_AlsoWithoutAStepId(bool withStepId)
    {
        var task = new ScriptedTask();
        task.Replies("1", ServiceTaskReplyResult.FailedPermanent("the archive refused the message"));
        await Start(task);

        RunOutcome run = await RunStep(SendIndex, stepId: withStepId ? _stepId : Guid.Empty);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, run.Status);
        Assert.Equal(ExecuteServiceTask.FailedReasonCode, ProblemTitle(run));
        Assert.Equal(0, Services.GetRequiredService<ApiTestStorageMetadata>().AggregateMutationRequestCount);
        Assert.Empty(_engine.Entries);
        Assert.Empty(_engine.Closed);
    }

    [Fact]
    public async Task ResumeAfterAPermanentFailure_WithNothingCommitted_DecidesAnew()
    {
        var task = new ScriptedTask(Shape.SingleStage);
        task.Stages("1", ServiceTaskResult.FailedPermanent("the archive is misconfigured"));
        task.Stages("2", ServiceTaskResult.EndTask("confirm"));
        await Start(task);

        RunOutcome failed = await RunStep(SingleStageIndex, delivered: false);
        RunOutcome resumed = await RunStep(SingleStageIndex, delivered: false);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, failed.Status);
        await AssertAgreement(storedRun: "2", AfterTheTask("confirm"), mailboxClosed: false, resumed);
    }

    /// <summary>
    /// Such a Storage commits a save that changed data without the result, and refuses one of the result alone with
    /// 400. Either way only Storage is to blame, and a retry would run the handler again for nothing.
    /// </summary>
    [Theory]
    [InlineData("1")]
    [InlineData(null)]
    public async Task StorageThatKeepsNoResult_FailsTheStepPermanentlyAtItsFirstSaveAndStartsNothing(string? run)
    {
        var task = new ScriptedTask();
        task.Replies(run, ServiceTaskReplyResult.EndTask("confirm"));
        await Start(task);
        Services.GetRequiredService<ApiTestStorageMetadata>().KeepsCallerResults = false;

        RunOutcome outcome = await RunStep(SendIndex);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, outcome.Status);
        Assert.Equal("ServiceTaskCommittedResultMissing", ProblemTitle(outcome));
        Assert.Contains("A Storage that does not keep a mutation's callerResult", ProblemDetail(outcome));
        Assert.DoesNotContain("earlier version of the app", ProblemDetail(outcome));
        Assert.Empty(_engine.Entries);
        Assert.Empty(_engine.Closed);
    }

    [Fact]
    public async Task PermanentFailureAfterALostAnswer_FailsTheStep_AndAResumeAdoptsTheCommittedResult()
    {
        var task = new ScriptedTask(Shape.SingleStage);
        task.Stages("1", ServiceTaskResult.EndTask("confirm"));
        task.Stages("2", ServiceTaskResult.FailedPermanent("the archive is unreachable for good"));
        task.Stages("3", ServiceTaskResult.EndTask("reject"));
        await Start(task);

        RunOutcome first = await RunStep(SingleStageIndex, delivered: false);
        RunOutcome failed = await RunStep(SingleStageIndex, delivered: false);
        IReadOnlyList<EngineEntry> afterFailure = [.. _engine.Entries];
        RunOutcome resumed = await RunStep(SingleStageIndex, delivered: false);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, failed.Status);
        Assert.Equal(AfterTheTask("confirm"), Assert.Single(afterFailure) with { State = "" });
        await AssertAgreement(storedRun: "1", AfterTheTask("confirm"), mailboxClosed: false, first, resumed);
    }

    public static TheoryData<string, string> StepsAndTheResultTheySave =>
        new()
        {
            { "stage", """{"kind":"completed"}""" },
            { "stage that changes data", """{"kind":"completed"}""" },
            { "stage that ends the task", """{"kind":"endTask","action":"confirm"}""" },
            { "send", """{"kind":"completed"}""" },
            { "reply handler that waits", """{"kind":"awaitNextReply"}""" },
            { "reply handler that completes", """{"kind":"completed"}""" },
            { "reply handler that ends the task", """{"kind":"endTask","action":"confirm"}""" },
            { "reply handler that changes data", """{"kind":"endTask","action":"confirm"}""" },
            { "timeout handler", """{"kind":"completed"}""" },
        };

    [Theory]
    [MemberData(nameof(StepsAndTheResultTheySave))]
    public async Task EveryStepOfAServiceTaskThatCompletes_SavesAndSendsItsResult(string item, string expectedResult)
    {
        RunOutcome outcome = item switch
        {
            "stage" => await RunScripted(task => task.Stages(null, ServiceTaskResult.Completed()), MiddleIndex),
            "stage that changes data" => await RunScripted(
                task => task.Stages("1", ServiceTaskResult.Completed()),
                MiddleIndex
            ),
            "stage that ends the task" => await RunScripted(
                task => task.Stages(null, ServiceTaskResult.EndTask("confirm")),
                MiddleIndex
            ),
            "send" => await RunScripted(task => task.Sends(null, ServiceTaskResult.Completed()), SendIndex),
            "reply handler that waits" => await RunScripted(
                task => task.Replies(null, ServiceTaskReplyResult.AwaitNextReply()),
                SendIndex,
                delivered: true
            ),
            "reply handler that completes" => await RunScripted(
                task => task.Replies(null, ServiceTaskReplyResult.Completed()),
                SendIndex,
                delivered: true
            ),
            "reply handler that ends the task" => await RunScripted(
                task => task.Replies(null, ServiceTaskReplyResult.EndTask("confirm")),
                SendIndex,
                delivered: true
            ),
            "reply handler that changes data" => await RunScripted(
                task => task.Replies("1", ServiceTaskReplyResult.EndTask("confirm")),
                SendIndex,
                delivered: true
            ),
            "timeout handler" => await RunScripted(
                task => task.Timeout.Enqueue(Decides(null, ServiceTaskResult.Completed())),
                SendIndex,
                closed: true
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(item), item, null),
        };

        Assert.Equal(HttpStatusCode.OK, outcome.Status);
        Assert.Equal([expectedResult], Services.GetRequiredService<ApiTestStorageMetadata>().SentCallerResults);

        async Task<RunOutcome> RunScripted(
            Action<ScriptedTask> script,
            int itemIndex,
            bool delivered = false,
            bool closed = false
        )
        {
            var task = new ScriptedTask();
            script(task);
            await Start(task);
            return await RunStep(itemIndex, delivered, closed: closed);
        }
    }

    [Theory]
    [InlineData(MiddleIndex, false)]
    [InlineData(SendIndex, false)]
    [InlineData(SendIndex, true)]
    public async Task StepWithoutAStepId_FailsBeforeItSavesAndStartsNothing(int itemIndex, bool delivered)
    {
        var task = new ScriptedTask();
        task.Sends("1", ServiceTaskResult.Completed());
        task.Stages("1", ServiceTaskResult.Completed());
        task.Replies("1", ServiceTaskReplyResult.EndTask("confirm"));
        await Start(task);

        RunOutcome run = await RunStep(itemIndex, delivered, stepId: Guid.Empty);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, run.Status);
        Assert.Equal("StepIdMissing", ProblemTitle(run));
        Assert.Equal(0, Services.GetRequiredService<ApiTestStorageMetadata>().AggregateMutationRequestCount);
        Assert.Empty(_engine.Entries);
        Assert.Empty(_engine.Closed);
    }

    [Fact]
    public async Task RunAfterTheInstanceMovedOn_FailsAsStaleAndStartsNothing()
    {
        var task = new ScriptedTask();
        task.Replies("1", ServiceTaskReplyResult.AwaitNextReply());
        task.Replies("2", ServiceTaskReplyResult.EndTask("confirm"));
        await Start(task);
        RunOutcome first = await RunStep(SendIndex);
        await CommitAsTheNextStep(first.Returned!);
        IReadOnlyList<EngineEntry> beforeTheLateRun = _engine.Entries;

        RunOutcome late = await RunStep(SendIndex);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, late.Status);
        Assert.Equal("StoragePreconditionFailedException", ProblemTitle(late));
        Assert.Equal(beforeTheLateRun, _engine.Entries);
        Assert.Empty(_engine.Closed);
        Assert.Equal("next", (await ReadStoredInstance()).DataValues?.GetValueOrDefault(RunKey));
    }

    [Fact]
    public async Task HandlerThatAbandonsItsChanges_FailsTheStepBeforeAnythingIsSaved()
    {
        var task = new ScriptedTask();
        task.Reply.Enqueue(context =>
        {
            context.InstanceDataMutator.AbandonAllChanges([
                new ValidationIssue { Severity = ValidationIssueSeverity.Error, Description = "abandoned" },
            ]);
            return Task.FromResult(ServiceTaskReplyResult.EndTask("confirm"));
        });
        await Start(task);

        RunOutcome run = await RunStep(SendIndex);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, run.Status);
        Assert.Equal("Data Abandonment", ProblemTitle(run));
        Assert.Equal(0, Services.GetRequiredService<ApiTestStorageMetadata>().AggregateMutationRequestCount);
        Assert.Empty(_engine.Entries);
        Assert.Empty(_engine.Closed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StepThatWritesThroughAnotherTokensOverride_FailsPermanentlyNamingTheOverride(bool endsTheTask)
    {
        var task = new ScriptedTask();
        task.Middle.Enqueue(context =>
        {
            WriteTheFileThroughACustomToken(context);
            return Task.FromResult(endsTheTask ? ServiceTaskResult.EndTask("confirm") : ServiceTaskResult.Completed());
        });
        await Start(task, file: "v1"u8.ToArray());

        RunOutcome run = await RunStep(MiddleIndex, delivered: false);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, run.Status);
        Assert.Equal(nameof(InstanceMutationCallerResultForbiddenException), ProblemTitle(run));
        Assert.Contains(nameof(IInstanceDataAccessor.OverrideAuthenticationMethod), run.Body, StringComparison.Ordinal);
        Assert.Empty(_engine.Entries);
        string denial = ServiceOwnerAuthorizationDiagnostics.Describe(
            Services.GetRequiredService<IAppMetadata>().ApplicationMetadata
        );
        Assert.DoesNotContain(
            Services.GetRequiredService<FakeLogCollector>().GetSnapshot(),
            record => record.Message.Contains(denial, StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task RunTheEngineDoesNotFlag_DoesNotAskStorageForACommittedSave()
    {
        var task = new ScriptedTask();
        task.Replies("1", ServiceTaskReplyResult.AwaitNextReply());
        task.Replies("2", ServiceTaskReplyResult.EndTask("confirm"));
        await Start(task);

        RunOutcome first = await RunStep(SendIndex);
        RunOutcome second = await RunStep(SendIndex);

        Assert.Equal(0, Services.GetRequiredService<ApiTestStorageMetadata>().CommittedMutationLookupCount);
        await AssertAgreement(storedRun: "1", Receiver(), mailboxClosed: false, first, second);
    }

    [Fact]
    public async Task FlaggedRunWithNothingCommitted_RunsItsHandlerAndSaves()
    {
        var task = new ScriptedTask();
        task.Replies("1", ServiceTaskReplyResult.EndTask("confirm"));
        await Start(task);

        RunOutcome run = await RunStep(SendIndex, previousAttemptUnsettled: true);

        var storage = Services.GetRequiredService<ApiTestStorageMetadata>();
        Assert.Equal(1, storage.CommittedMutationLookupCount);
        Assert.Equal(["""{"kind":"endTask","action":"confirm"}"""], storage.SentCallerResults);
        await AssertAgreement(storedRun: "1", AfterWorkflow("confirm"), mailboxClosed: true, run);
    }

    public static TheoryData<string> StepsWhoseAnswerIsLost =>
        [
            "reply handler that waits",
            "reply handler that ends the task",
            "timeout handler",
            "send",
            "stage",
            "stage that ends the task without a mailbox",
        ];

    /// <summary>
    /// Each handler is scripted for one run only, so a second run of it fails the step: the flagged run must go on
    /// from the committed save without running the handler, and without saving again.
    /// </summary>
    [Theory]
    [MemberData(nameof(StepsWhoseAnswerIsLost))]
    public async Task FlaggedRunAfterALostAnswer_GoesOnAsTheCommittedRunDidWithoutRunningItsHandler(string step)
    {
        (ScriptedTask task, int itemIndex, bool delivered, bool closed, EngineEntry expected, bool mailboxClosed) =
            step switch
            {
                "reply handler that waits" => (
                    Scripted(task => task.Replies("1", ServiceTaskReplyResult.AwaitNextReply())),
                    SendIndex,
                    true,
                    false,
                    Receiver(),
                    false
                ),
                "reply handler that ends the task" => (
                    Scripted(task => task.Replies("1", ServiceTaskReplyResult.EndTask("confirm"))),
                    SendIndex,
                    true,
                    false,
                    AfterWorkflow("confirm"),
                    true
                ),
                "timeout handler" => (
                    Scripted(task => task.Timeout.Enqueue(Decides("1", ServiceTaskResult.Completed()))),
                    SendIndex,
                    false,
                    true,
                    Continuation(MiddleIndex),
                    true
                ),
                "send" => (
                    Scripted(task => task.Sends("1", ServiceTaskResult.Completed())),
                    SendIndex,
                    false,
                    false,
                    FirstReceiver(),
                    false
                ),
                "stage" => (
                    Scripted(task => task.Stages("1", ServiceTaskResult.Completed())),
                    MiddleIndex,
                    false,
                    false,
                    Continuation(LastIndex),
                    false
                ),
                "stage that ends the task without a mailbox" => (
                    Scripted(task => task.Stages("1", ServiceTaskResult.EndTask("confirm")), Shape.SingleStage),
                    SingleStageIndex,
                    false,
                    false,
                    AfterTheTask("confirm"),
                    false
                ),
                _ => throw new ArgumentOutOfRangeException(nameof(step), step, null),
            };
        await Start(task);
        var storage = Services.GetRequiredService<ApiTestStorageMetadata>();

        RunOutcome first = await RunStep(itemIndex, delivered, closed: closed);
        RunOutcome flagged = await RunStep(itemIndex, delivered, closed: closed, previousAttemptUnsettled: true);

        Assert.Equal(1, storage.AggregateMutationRequestCount);
        Assert.Equal(1, storage.CommittedMutationLookupCount);
        await AssertAgreement(storedRun: "1", expected, mailboxClosed, first, flagged);

        static ScriptedTask Scripted(Action<ScriptedTask> script, Shape shape = Shape.External)
        {
            var task = new ScriptedTask(shape);
            script(task);
            return task;
        }
    }

    [Fact]
    public async Task FlaggedRunAfterTheEnqueueFailed_EnqueuesWhatTheCommittedRunDecidedWithoutRunningItsHandler()
    {
        var task = new ScriptedTask();
        task.Replies("1", ServiceTaskReplyResult.AwaitNextReply());
        await Start(task);
        _engine.FailNextEnqueue = true;

        // The test server hands the relay's exception to the client, where real hosting answers the engine a 500.
        await Assert.ThrowsAsync<HttpRequestException>(() => RunStep(SendIndex));
        RunOutcome flagged = await RunStep(SendIndex, previousAttemptUnsettled: true);

        await AssertAgreement(storedRun: "1", Receiver(), mailboxClosed: false, flagged);
    }

    /// <summary>
    /// What another run committed under the step's key, and how the save of a run that decided itself answers it.
    /// The flagged run answers the same without running its handler.
    /// </summary>
    [Theory]
    [InlineData(null, HttpStatusCode.UnprocessableEntity, "ServiceTaskCommittedResultMissing")]
    [InlineData("""{"kind":"release"}""", HttpStatusCode.InternalServerError, "ServiceTaskCommittedResultUnreadable")]
    [InlineData("""{"kind":"awaitNextReply"}""", HttpStatusCode.UnprocessableEntity, "ServiceTaskResultMismatch")]
    public async Task FlaggedRun_WhenTheCommittedResultCannotBeFollowed_AnswersAsTheSaveDoesWithoutRunningItsHandler(
        string? committedResult,
        HttpStatusCode expectedStatus,
        string expectedTitle
    )
    {
        await Start(new ScriptedTask());
        await CommitAsAnotherRun(committedResult);

        RunOutcome run = await RunStep(MiddleIndex, delivered: false, previousAttemptUnsettled: true);

        Assert.Equal(expectedStatus, run.Status);
        Assert.Equal(expectedTitle, ProblemTitle(run));
        Assert.Equal(1, Services.GetRequiredService<ApiTestStorageMetadata>().AggregateMutationRequestCount);
        Assert.Empty(_engine.Entries);
        Assert.Empty(_engine.Closed);
    }

    [Fact]
    public async Task FlaggedRunAfterTheInstanceMovedOn_RunsItsHandlerAndIsRefusedAsStaleAtItsSave()
    {
        var task = new ScriptedTask();
        task.Replies("1", ServiceTaskReplyResult.AwaitNextReply());
        task.Replies("2", ServiceTaskReplyResult.EndTask("confirm"));
        await Start(task);
        RunOutcome first = await RunStep(SendIndex);
        await CommitAsTheNextStep(first.Returned!);
        IReadOnlyList<EngineEntry> beforeTheLateRun = _engine.Entries;

        RunOutcome late = await RunStep(SendIndex, previousAttemptUnsettled: true);

        Assert.Empty(task.Reply);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, late.Status);
        Assert.Equal("StoragePreconditionFailedException", ProblemTitle(late));
        Assert.Equal(beforeTheLateRun, _engine.Entries);
        Assert.Equal("next", (await ReadStoredInstance()).DataValues?.GetValueOrDefault(RunKey));
    }

    /// <summary>
    /// Through the whole request pipeline, where the global conflict filter would answer the escaping exception with
    /// a 409 that the engine does not retry.
    /// </summary>
    [Fact]
    public async Task StaleReadThatEscapesTheCommand_IsAnsweredAsAStaleRead()
    {
        await Start(new ScriptedTask(Shape.SingleStage), file: "v1"u8.ToArray());
        DataElement file = Assert.Single(ReadState(_incomingState!).Instance.Data);
        Services
            .GetRequiredService<ApiTestStorageMetadata>()
            .BumpDataElementBeforeNextContentRead(
                new InstanceIdentifier(InstanceOwnerPartyId, _instanceGuid),
                Guid.Parse(file.Id)
            );

        var payload = new AppCallbackPayload
        {
            CommandKey = UncaughtReadCommand.Key,
            ExecutionReferenceTime = DateTimeOffset.UnixEpoch,
            WorkflowId = _workflowId,
            StepId = _stepId,
            State = _incomingState,
        };
        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _client!.PostAsync(
            $"{Org}/{App}/instances/{InstanceOwnerPartyId}/{_instanceGuid}/workflow-engine-callbacks/{UncaughtReadCommand.Key}",
            content
        );

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(
            "Stale Read",
            JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString()
        );
        Assert.Equal(0, Services.GetRequiredService<ApiTestStorageMetadata>().AggregateMutationRequestCount);
    }

    /// <summary>Reads the instance's one file without catching what the read throws, as app code can.</summary>
    private sealed class UncaughtReadCommand : IWorkflowEngineCommand
    {
        public const string Key = "ReadsTheFileWithoutCatching";

        public string GetKey() => Key;

        public async Task<WorkflowEngineCommandResult> Execute(WorkflowEngineCommandContext context)
        {
            await context.InstanceDataMutator.GetBinaryData(Assert.Single(context.InstanceDataMutator.Instance.Data));
            return new SuccessfulWorkflowEngineCommandResult();
        }
    }

    private static void WriteTheFileThroughACustomToken(StageContext context)
    {
        DataElement file = Assert.Single(context.InstanceDataMutator.Instance.Data);
        context.InstanceDataMutator.OverrideAuthenticationMethod(
            context.InstanceDataMutator.GetDataType(file),
            StorageAuthenticationMethod.Custom(() =>
                throw new NotSupportedException("The fake Storage takes no token.")
            )
        );
        context.InstanceDataMutator.UpdateBinaryDataElement(file, FileContentType, "v2"u8.ToArray());
    }

    private enum Shape
    {
        External,
        SingleStage,
    }

    /// <summary>
    /// The pipeline of <see cref="Shape.External"/>: an external stage, whose mailbox the incoming state carries, a
    /// stage, and a last stage. Of <see cref="Shape.SingleStage"/>: one stage, with no mailbox carried.
    /// Each run of a handler takes the next of its scripted decisions.
    /// </summary>
    private sealed class ScriptedTask(Shape shape = Shape.External) : IServiceTask
    {
        public string Type => ServiceTaskType;

        public bool CarriesAMailbox => shape == Shape.External;

        public Queue<Func<StageContext, Task<ServiceTaskResult>>> Send { get; } = new();

        public Queue<Func<StageContext, Task<ServiceTaskReplyResult>>> Reply { get; } = new();

        public Queue<Func<StageContext, Task<ServiceTaskResult>>> Timeout { get; } = new();

        public Queue<Func<StageContext, Task<ServiceTaskResult>>> Middle { get; } = new();

        public Queue<Func<StageContext, Task<ServiceTaskResult>>> Last { get; } = new();

        public void Sends(string? run, ServiceTaskResult result) => Send.Enqueue(Decides(run, result));

        public void Replies(string? run, ServiceTaskReplyResult result) => Reply.Enqueue(Decides(run, result));

        public void Stages(string? run, ServiceTaskResult result) => Middle.Enqueue(Decides(run, result));

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline)
        {
            if (shape == Shape.SingleStage)
            {
                pipeline.Stage(context => Next(Middle)(context));
                return;
            }

            pipeline
                .ExternalStage(
                    (context, _) => Next(Send)(context),
                    (context, _) => Next(Reply)(context),
                    timeout: TimeSpan.FromDays(3),
                    onTimeout: context => Next(Timeout)(context)
                )
                .Stage(context => Next(Middle)(context))
                .Stage(context => Next(Last)(context));
        }

        private static T Next<T>(Queue<T> runs)
        {
            lock (runs)
            {
                return runs.Dequeue();
            }
        }
    }

    private static Func<StageContext, Task<TResult>> Decides<TResult>(string? run, TResult result) =>
        context =>
        {
            if (run is not null)
            {
                Instance instance = context.InstanceDataMutator.Instance;
                instance.DataValues ??= [];
                instance.DataValues[RunKey] = run;
            }

            return Task.FromResult(result);
        };

    /// <summary>One workflow the engine holds under an idempotency key, and the state it starts from.</summary>
    private sealed record EngineEntry(string Key, string Workflow, string State);

    private EngineEntry FirstReceiver() =>
        new(
            _stepId.ToString(),
            $"{ProcessNextRequestFactory.MailboxReceiveOperationIdPrefix} Task_1 · {SendIndex} "
                + $"[{ExecuteServiceTask.Key}: {SendIndex}] on {_mailboxId}",
            ""
        );

    private EngineEntry Receiver() =>
        new(
            _stepId.ToString(),
            $"{ProcessNextRequestFactory.MailboxReceiveOperationIdPrefix} Task_1 · after message 0 "
                + $"[{ExecuteServiceTask.Key}: {SendIndex}] on {_mailboxId}",
            ""
        );

    private EngineEntry Continuation(int itemIndex) =>
        new(
            _stepId.ToString(),
            $"{ProcessNextRequestFactory.ServiceTaskStageOperationIdPrefix} Task_1 · {itemIndex} "
                + $"[{ExecuteServiceTask.Key}: {itemIndex}]",
            ""
        );

    /// <summary>The next transition, which the relay enqueues after it closed the task's mailbox.</summary>
    private EngineEntry AfterWorkflow(string? action) => new(_stepId.ToString(), $"process/next {action}", "");

    /// <summary>The next transition of a task with no mailbox open, which the callback enqueues itself.</summary>
    private EngineEntry AfterTheTask(string? action) => new($"after {_workflowId}", $"process/next {action}", "");

    /// <summary>
    /// The engine as the callback sees it: an enqueue under a key it already holds joins the workflow when it asks
    /// for the same one, and is answered 409 when it asks for another, as the engine does.
    /// </summary>
    private sealed class RecordingEngine : IWorkflowEngineClient
    {
        private readonly object _gate = new();
        private readonly List<EngineEntry> _entries = [];
        private readonly HashSet<Guid> _closed = [];

        public bool FailNextEnqueue { get; set; }

        public IReadOnlyList<EngineEntry> Entries
        {
            get
            {
                lock (_gate)
                {
                    return [.. _entries];
                }
            }
        }

        public IReadOnlyCollection<Guid> Closed
        {
            get
            {
                lock (_gate)
                {
                    return [.. _closed];
                }
            }
        }

        public void Enqueue(string key, string workflow, string state)
        {
            lock (_gate)
            {
                if (_entries.Find(entry => entry.Key == key) is { } existing)
                {
                    if (existing.Workflow != workflow)
                    {
                        throw new HttpRequestException(
                            $"409: key {key} holds '{existing.Workflow}', not '{workflow}'.",
                            null,
                            HttpStatusCode.Conflict
                        );
                    }

                    return;
                }

                _entries.Add(new EngineEntry(key, workflow, state));
            }
        }

        public Task<WorkflowEnqueueResponse.Accepted> EnqueueWorkflows(
            string ns,
            string idempotencyKey,
            string? collectionKey,
            WorkflowEnqueueRequest request,
            CancellationToken cancellationToken = default
        )
        {
            lock (_gate)
            {
                if (FailNextEnqueue)
                {
                    FailNextEnqueue = false;
                    throw new HttpRequestException("engine unreachable");
                }
            }

            WorkflowRequest workflow = Assert.Single(request.Workflows);
            string steps = string.Join(", ", workflow.Steps.Select(step => step.OperationId));
            string mailbox = workflow.Mailbox is { } target ? $" on {target.Id}" : "";
            Enqueue(idempotencyKey, $"{workflow.OperationId} [{steps}]{mailbox}", workflow.State!);
            return Task.FromResult(
                new WorkflowEnqueueResponse.Accepted
                {
                    Workflows = [new WorkflowResult { DatabaseId = Guid.NewGuid(), Namespace = ns }],
                }
            );
        }

        public Task<MailboxResponse?> CloseMailbox(
            string ns,
            Guid mailboxId,
            CancellationToken cancellationToken = default
        )
        {
            lock (_gate)
            {
                _closed.Add(mailboxId);
            }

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

    private sealed record RunOutcome(HttpStatusCode Status, WorkflowCallbackState? Returned, string Body);

    private static string? ProblemTitle(RunOutcome run) =>
        JsonDocument.Parse(run.Body).RootElement.GetProperty("title").GetString();

    private static string ProblemDetail(RunOutcome run) =>
        JsonDocument.Parse(run.Body).RootElement.GetProperty("detail").GetString()!;

    private async Task Start(ScriptedTask task, byte[]? file = null)
    {
        _client = GetRootedClient(
            Org,
            App,
            configureServices: services =>
            {
                services.AddSingleton<IServiceTask>(task);
                services.AddSingleton<IWorkflowEngineCommand>(new UncaughtReadCommand());
                services.AddSingleton<IWorkflowEngineClient>(_engine);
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
                        // Without a key of its own, the after-workflow is keyed on the workflow it depends on.
                        (_, _, workflowId, _, state, _, action, idempotencyKey, _) =>
                            _engine.Enqueue(idempotencyKey ?? $"after {workflowId}", $"process/next {action}", state)
                    )
                    .Returns(Task.CompletedTask);
                services.AddSingleton(processEngine.Object);
            }
        );
        _client.DefaultRequestHeaders.Add("Collection-Key", $"{InstanceOwnerPartyId}/{_instanceGuid}");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Services.GenerateCallbackToken(
                _instanceGuid,
                commandKeys: [ExecuteServiceTask.Key, UncaughtReadCommand.Key]
            )
        );

        var instance = new Instance
        {
            Id = $"{InstanceOwnerPartyId}/{_instanceGuid}",
            AppId = $"{Org}/{App}",
            Org = Org,
            InstanceOwner = new InstanceOwner { PartyId = InstanceOwnerPartyId.ToString() },
            Data = [],
            Process = new ProcessState
            {
                Status = ProcessStatus.Processing,
                CurrentTask = new ProcessElementInfo { ElementId = "Task_1" },
            },
        };
        await TestData.WriteInstance(instance);
        if (file is not null)
        {
            using var content = new MemoryStream(file);
            DataElementWithStorageMetadata inserted = await Services
                .GetRequiredService<IDataClientWithStorageMetadata>()
                .InsertBinaryDataWithStorageMetadata(
                    instance.Id,
                    FileDataType,
                    FileContentType,
                    "file.json",
                    content,
                    generatedFromTask: null,
                    StorageAuthenticationMethod.ServiceOwner(),
                    preconditions: null,
                    CancellationToken.None
                );
            instance.Data.Add(inserted.DataElement);
        }

        StorageVersionMetadata versions = Services.GetRequiredService<ApiTestStorageMetadata>().GetVersions(instance);
        var incoming = new WorkflowCallbackState
        {
            Instance = instance,
            InstanceVersion = versions.InstanceVersion!.Value,
            ProcessStateVersion = versions.ProcessStateVersion!.Value,
            FormData = [],
            Mailboxes = task.CarriesAMailbox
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
        _mailboxCarried = task.CarriesAMailbox;
        _incomingState = Services
            .GetRequiredService<WorkflowStateSigner>()
            .Sign(JsonSerializer.Serialize(incoming), SigningDomain.CallbackState);
    }

    /// <summary>Runs the step once more: the same step id, payload and incoming state on every run.</summary>
    private async Task<RunOutcome> RunStep(
        int itemIndex,
        bool delivered = true,
        Guid? stepId = null,
        bool closed = false,
        bool previousAttemptUnsettled = false
    )
    {
        var payload = new AppCallbackPayload
        {
            CommandKey = ExecuteServiceTask.Key,
            ExecutionReferenceTime = DateTimeOffset.UnixEpoch,
            WorkflowId = _workflowId,
            StepId = stepId ?? _stepId,
            Mailbox =
                closed ? Closed()
                : delivered ? Delivered()
                : null,
            Payload = CommandPayloadSerializer.Serialize(new ExecuteServiceTaskPayload(ServiceTaskType, itemIndex)),
            State = _incomingState,
            PreviousAttemptUnsettled = previousAttemptUnsettled,
        };

        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _client!.PostAsync(
            $"{Org}/{App}/instances/{InstanceOwnerPartyId}/{_instanceGuid}/workflow-engine-callbacks/{ExecuteServiceTask.Key}",
            content
        );

        string body = await response.Content.ReadAsStringAsync();
        WorkflowCallbackState? returned = null;
        if (response.StatusCode == HttpStatusCode.OK)
        {
            var callbackResponse = JsonSerializer.Deserialize<AppCallbackResponse>(body, JsonSerializerOptions);
            returned = ReadState(callbackResponse!.State!);
        }

        return new RunOutcome(response.StatusCode, returned, body);
    }

    private AppCallbackMailbox Delivered()
    {
        const string key = "archive-receipt-1";
        return new AppCallbackMailbox
        {
            Id = _mailboxId,
            Seq = 0,
            Delivery = new AppCallbackMailboxDelivery
            {
                IdempotencyKey = key,
                Payload = Services
                    .GetRequiredService<MailboxDeliveryEnvelope>()
                    .Wrap("<receipt/>", _mailboxId, ServiceTaskType, key),
                AcceptedAt = DateTimeOffset.UnixEpoch,
            },
        };
    }

    private static AppCallbackMailbox Closed() =>
        new()
        {
            Id = _mailboxId,
            Seq = 0,
            DisposedReason = MailboxDisposedReason.Deadline,
        };

    /// <summary>A save under this step's key that another run, of this version or another, committed first.</summary>
    private async Task CommitAsAnotherRun(string? callerResult)
    {
        WorkflowCallbackState incoming = ReadState(_incomingState!);
        var mutation = new StorageInstanceMutationRequest
        {
            ExpectedProcessStatus = ProcessStatus.Processing,
            CallerResult = callerResult,
        };
        mutation.DataValues[RunKey] = "other";
        await Services
            .GetRequiredService<IInstanceMutationClient>()
            .CommitInstanceMutationWithStorageMetadata(
                InstanceOwnerPartyId,
                _instanceGuid,
                mutation,
                new Dictionary<string, StorageInstanceMutationContent>(),
                StorageAuthenticationMethod.ServiceOwner(),
                new StorageWritePreconditions(
                    ProcessStateVersion: incoming.ProcessStateVersion,
                    InstanceVersion: incoming.InstanceVersion,
                    IdempotencyKey: _stepId.ToString()
                ),
                CancellationToken.None
            );
    }

    /// <summary>A save of a later step, which raises the instance past the version this step's save produced.</summary>
    private async Task CommitAsTheNextStep(WorkflowCallbackState after)
    {
        var mutation = new StorageInstanceMutationRequest { ExpectedProcessStatus = ProcessStatus.Processing };
        mutation.DataValues[RunKey] = "next";
        await Services
            .GetRequiredService<IInstanceMutationClient>()
            .CommitInstanceMutationWithStorageMetadata(
                InstanceOwnerPartyId,
                _instanceGuid,
                mutation,
                new Dictionary<string, StorageInstanceMutationContent>(),
                StorageAuthenticationMethod.ServiceOwner(),
                new StorageWritePreconditions(
                    ProcessStateVersion: after.ProcessStateVersion,
                    InstanceVersion: after.InstanceVersion,
                    IdempotencyKey: Guid.NewGuid().ToString()
                ),
                CancellationToken.None
            );
    }

    private WorkflowCallbackState ReadState(string state) =>
        JsonSerializer.Deserialize<WorkflowCallbackState>(
            Services.GetRequiredService<WorkflowStateSigner>().Verify(state, SigningDomain.CallbackState)
        )!;

    private Task<Instance> ReadStoredInstance() =>
        InstanceClientMockSi.ReadJsonFile<Instance>(
            TestData.GetInstancePath(Org, App, InstanceOwnerPartyId, _instanceGuid)
        );

    /// <summary>
    /// Storage holds the data of the run that committed; the engine holds at most the one continuation that run's
    /// result asks for, started on that data; every run that answered 200 answered with that data too.
    /// </summary>
    private async Task AssertAgreement(
        string? storedRun,
        EngineEntry? expectedEntry,
        bool mailboxClosed,
        params RunOutcome[] runs
    )
    {
        Assert.Equal(storedRun, (await ReadStoredInstance()).DataValues?.GetValueOrDefault(RunKey));

        if (expectedEntry is null)
        {
            Assert.Empty(_engine.Entries);
        }
        else
        {
            EngineEntry entry = Assert.Single(_engine.Entries);
            Assert.Equal(expectedEntry, entry with { State = "" });
            Assert.Equal(storedRun, ReadState(entry.State).Instance.DataValues?.GetValueOrDefault(RunKey));
        }

        Assert.Equal(mailboxClosed, _engine.Closed.Contains(_mailboxId));
        Assert.All(
            runs,
            run =>
            {
                Assert.Equal(HttpStatusCode.OK, run.Status);
                Assert.Equal(storedRun, run.Returned!.Instance.DataValues?.GetValueOrDefault(RunKey));
                Assert.Equal(_mailboxCarried && !mailboxClosed, run.Returned.Mailboxes?.ContainsKey("0") is true);
            }
        );
    }
}
