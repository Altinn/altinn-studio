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
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Helpers;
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
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Moq;
using Xunit;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

// Each attempt writes its own marker so the test can compare Storage, callback state and successor state.
public class WorkflowEngineCallbackControllerStepRerunTests : ApiTestBase
{
    private const string Org = "tdd";
    private const string App = "contributer-restriction";
    private const int InstanceOwnerPartyId = 500600;
    private const string ServiceTaskType = "step-rerun-probe";
    private const string RunKey = "run";
    private const string FileDataType = "specificFileType";
    private const string FileContentType = "application/json";

    private const int SendIndex = 0;
    private const int FirstStageIndex = 0;
    private const int SecondStageIndex = 1;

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
    public async Task Replay_ConflictingReplyVerdicts_FollowsTheFirstSave(bool waitFirst)
    {
        var task = new ScriptedTask();
        var wait = ServiceTaskReplyResult.AwaitNextReply();
        var end = ServiceTaskReplyResult.EndTask("confirm");
        task.Replies(null, waitFirst ? wait : end);
        task.Replies("2", waitFirst ? end : wait);
        await Start(task);

        RunOutcome first = await RunStep(SendIndex);
        RunOutcome second = await RunStep(SendIndex);

        await AssertAgreement(null, waitFirst ? Receiver() : AfterWorkflow("confirm"), !waitFirst, first, second);
    }

    [Fact]
    public async Task Resume_AfterResultExpires_CannotEnqueueADifferentSuccessor()
    {
        var task = new ScriptedTask(Shape.TwoStages);
        task.Stages(null, ServiceTaskResult.Completed());
        task.Stages(null, ServiceTaskResult.EndTask("reject"));
        await Start(task);

        RunOutcome first = await RunStep(0, delivered: false);
        Services.GetRequiredService<ApiTestStorageMetadata>().ExpireMutation(_stepId);
        HttpRequestException conflict = await Assert.ThrowsAsync<HttpRequestException>(() =>
            RunStep(0, delivered: false, earlierAttemptUnsettled: true)
        );

        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        await AssertAgreement(null, Continuation(1), false, first);
    }

    [Fact]
    public async Task Replay_StageWhoseSecondRunWritesNothing_GoesOnWithTheFirstRunsDataAndTheNextStepSaves()
    {
        var task = new ScriptedTask(Shape.TwoStages);
        task.Stages("1", ServiceTaskResult.Completed());
        task.Stages(run: null, ServiceTaskResult.Completed());
        task.Last.Enqueue(Decides("next", ServiceTaskResult.EndTask("confirm")));
        await Start(task);

        RunOutcome first = await RunStep(FirstStageIndex, delivered: false);
        RunOutcome second = await RunStep(FirstStageIndex, delivered: false);
        EngineEntry continuation = Assert.Single(_engine.Entries);
        Assert.Equal(Continuation(SecondStageIndex), continuation with { State = "" });
        _incomingState = continuation.State;
        RunOutcome next = await RunStep(SecondStageIndex, delivered: false, stepId: Guid.NewGuid());

        Assert.All([first, second], run => Assert.Equal("1", run.Returned!.Instance.DataValues?[RunKey]));
        Assert.Equal(HttpStatusCode.OK, next.Status);
        Assert.Equal("next", (await ReadStoredInstance()).DataValues?.GetValueOrDefault(RunKey));
    }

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

    [Fact]
    public async Task PermanentFailure_SendsNoSaveAndStartsNothing()
    {
        var task = new ScriptedTask();
        task.Replies("1", ServiceTaskReplyResult.FailedPermanent("the archive refused the message"));
        await Start(task);

        RunOutcome run = await RunStep(SendIndex);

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

        RunOutcome failed = await RunStep(FirstStageIndex, delivered: false);
        RunOutcome resumed = await RunStep(FirstStageIndex, delivered: false, earlierAttemptUnsettled: true);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, failed.Status);
        await AssertAgreement(storedRun: "2", AfterWorkflow("confirm"), mailboxClosed: false, resumed);
    }

    [Theory]
    [InlineData(4096, HttpStatusCode.OK)]
    [InlineData(4097, HttpStatusCode.UnprocessableEntity)]
    public async Task EndTask_StorageLimitAppliesToTheSerializedResult(int length, HttpStatusCode expected)
    {
        int overhead = ServiceTaskVerdictFormat.Write(new ServiceTaskVerdict.EndTask("ø")).Length;
        var task = new ScriptedTask(Shape.TwoStages);
        task.Stages(null, ServiceTaskResult.EndTask(new string('a', length - overhead) + "ø"));
        await Start(task);

        RunOutcome run = await RunStep(0, delivered: false);

        Assert.Equal(expected, run.Status);
        if (expected == HttpStatusCode.UnprocessableEntity)
        {
            Assert.Equal("ServiceTaskResultTooLong", ProblemTitle(run));
            var storage = Services.GetRequiredService<ApiTestStorageMetadata>();
            Assert.Equal(0, storage.AggregateMutationRequestCount);
            Assert.Equal(0, storage.CommittedMutationLookupCount);
            Assert.Empty(_engine.Entries);
        }
    }

    [Fact]
    public async Task StorageThatCommitsTheSaveWithoutItsResult_FailsTheStepPermanentlyAndStartsNothing()
    {
        var task = new ScriptedTask();
        task.Replies("1", ServiceTaskReplyResult.EndTask("confirm"));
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

    // Storage can also return 400 until the new app metadata reaches it.
    [Fact]
    public async Task StorageRefusingTheSaveWith400_FailsTheStepRetryably()
    {
        var task = new ScriptedTask();
        task.Replies(null, ServiceTaskReplyResult.EndTask("confirm"));
        await Start(task);
        Services.GetRequiredService<ApiTestStorageMetadata>().KeepsCallerResults = false;

        PlatformHttpException refusal = await Assert.ThrowsAsync<PlatformHttpException>(() => RunStep(SendIndex));

        Assert.Equal(HttpStatusCode.BadRequest, refusal.StatusCode);
        Assert.Empty(_engine.Entries);
        Assert.Empty(_engine.Closed);
    }

    [Fact]
    public async Task EmptyStepId_IsRejectedBeforeLookupOrHandlerExecution()
    {
        var task = new ScriptedTask();
        task.Sends(null, ServiceTaskResult.Completed());
        await Start(task);

        RunOutcome run = await RunStep(SendIndex, delivered: false, stepId: Guid.Empty, earlierAttemptUnsettled: true);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, run.Status);
        Assert.Equal("StepIdMissing", ProblemTitle(run));
        Assert.Single(task.Send);
        var storage = Services.GetRequiredService<ApiTestStorageMetadata>();
        Assert.Equal(0, storage.CommittedMutationLookupCount);
        Assert.Equal(0, storage.AggregateMutationRequestCount);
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
        var task = new ScriptedTask(Shape.SingleStage);
        task.Stage.Enqueue(context =>
        {
            WriteTheFileThroughACustomToken(context);
            return Task.FromResult(endsTheTask ? ServiceTaskResult.EndTask("confirm") : ServiceTaskResult.Completed());
        });
        await Start(task, file: "v1"u8.ToArray());

        RunOutcome run = await RunStep(FirstStageIndex, delivered: false);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, run.Status);
        Assert.Equal(nameof(InstanceMutationCallerResultForbiddenException), ProblemTitle(run));
        Assert.Contains(nameof(IInstanceDataAccessor.OverrideAuthenticationMethod), run.Body, StringComparison.Ordinal);
        Assert.Empty(_engine.Entries);
        string denial = ServiceOwnerAuthorizationDiagnostics.Describe(
            Services.GetRequiredService<IAppMetadata>().ApplicationMetadata
        );
        IReadOnlyList<FakeLogRecord> records = Services.GetRequiredService<FakeLogCollector>().GetSnapshot();
        Assert.DoesNotContain(records, record => record.Message.Contains(denial, StringComparison.Ordinal));
        FakeLogRecord failure = Assert.Single(
            records,
            record => record.Exception is InstanceMutationCallerResultForbiddenException
        );
        Assert.Equal(LogLevel.Error, failure.Level);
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

        RunOutcome run = await RunStep(SendIndex, earlierAttemptUnsettled: true);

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

    // A second invocation would exhaust the scripted handler.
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
                    Continuation(1),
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
                    Scripted(task => task.Stages("1", ServiceTaskResult.Completed()), Shape.TwoStages),
                    FirstStageIndex,
                    false,
                    false,
                    Continuation(SecondStageIndex),
                    false
                ),
                "stage that ends the task without a mailbox" => (
                    Scripted(task => task.Stages("1", ServiceTaskResult.EndTask("confirm")), Shape.SingleStage),
                    FirstStageIndex,
                    false,
                    false,
                    AfterWorkflow("confirm"),
                    false
                ),
                _ => throw new ArgumentOutOfRangeException(nameof(step), step, null),
            };
        await Start(task);
        var storage = Services.GetRequiredService<ApiTestStorageMetadata>();

        RunOutcome first = await RunStep(itemIndex, delivered, closed: closed);
        RunOutcome flagged = await RunStep(itemIndex, delivered, closed: closed, earlierAttemptUnsettled: true);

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
        RunOutcome flagged = await RunStep(SendIndex, earlierAttemptUnsettled: true);

        await AssertAgreement(storedRun: "1", Receiver(), mailboxClosed: false, flagged);
    }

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
        await Start(new ScriptedTask(Shape.SingleStage));
        await CommitAsAnotherRun(committedResult);

        RunOutcome run = await RunStep(FirstStageIndex, delivered: false, earlierAttemptUnsettled: true);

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

        RunOutcome late = await RunStep(SendIndex, earlierAttemptUnsettled: true);

        Assert.Empty(task.Reply);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, late.Status);
        Assert.Equal("StoragePreconditionFailedException", ProblemTitle(late));
        Assert.Equal(beforeTheLateRun, _engine.Entries);
        Assert.Equal("next", (await ReadStoredInstance()).DataValues?.GetValueOrDefault(RunKey));
    }

    [Fact]
    public async Task ReplyThatCatchesAStaleRead_FollowsTheCommittedVerdictWithoutSaving()
    {
        var task = new ScriptedTask();
        task.Reply.Enqueue(context =>
        {
            var data = context.InstanceDataMutator;
            data.UpdateBinaryDataElement(Assert.Single(data.Instance.Data), FileContentType, "v2"u8.ToArray());
            return Task.FromResult(ServiceTaskReplyResult.AwaitNextReply());
        });
        Exception? readFailure = null;
        task.Reply.Enqueue(async context =>
        {
            var data = context.InstanceDataMutator;
            readFailure = await Record.ExceptionAsync(() => data.GetBinaryData(Assert.Single(data.Instance.Data)));
            return ServiceTaskReplyResult.EndTask("confirm");
        });
        await Start(task, file: "v1"u8.ToArray());

        RunOutcome first = await RunStep(SendIndex);
        RunOutcome overlapping = await RunStep(SendIndex);

        Assert.IsType<DataElementContentConflictException>(readFailure);
        var storage = Services.GetRequiredService<ApiTestStorageMetadata>();
        Assert.Equal(1, storage.AggregateMutationRequestCount);
        Assert.Equal(1, storage.CommittedMutationLookupCount);
        await AssertAgreement(null, Receiver(), mailboxClosed: false, first, overlapping);
    }

    [Fact]
    public async Task VersionConflictInASeparateUnitOfWork_RemainsAConflict()
    {
        var task = new ScriptedTask(Shape.SingleStage);
        task.Stage.Enqueue(async context =>
        {
            var instance = context.InstanceDataMutator.Instance;
            var reader = await Services
                .GetRequiredService<InstanceDataUnitOfWorkInitializer>()
                .Init(
                    instance,
                    StorageVersionMetadata.Empty,
                    "Task_1",
                    language: null,
                    StorageAuthenticationMethod.ServiceOwner()
                );
            await reader.GetBinaryData(Assert.Single(instance.Data));
            return ServiceTaskResult.Completed();
        });
        await Start(task, file: "v1"u8.ToArray());
        ReplaceFileOnNextRead();

        RunOutcome run = await RunStep(FirstStageIndex, delivered: false);

        Assert.Equal(HttpStatusCode.Conflict, run.Status);
        Assert.Equal("Data element content conflict", ProblemTitle(run));
    }

    // An unhandled read conflict would reach the global filter and return 409.
    [Fact]
    public async Task StaleReadThatEscapesTheCommand_IsSettledByTheLookupAndLogged()
    {
        await Start(new ScriptedTask(Shape.SingleStage), file: "v1"u8.ToArray());
        ReplaceFileOnNextRead();

        var payload = new AppCallbackPayload
        {
            CommandKey = UncaughtReadCommand.Key,
            ExecutionReferenceTime = DateTimeOffset.UnixEpoch,
            WorkflowId = _workflowId,
            StepId = _stepId,
            State = _incomingState,
        };
        RunOutcome run = await Post(payload);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, run.Status);
        Assert.Equal("Stale Read", ProblemTitle(run));
        var storage = Services.GetRequiredService<ApiTestStorageMetadata>();
        Assert.Equal(1, storage.CommittedMutationLookupCount);
        Assert.Equal(0, storage.AggregateMutationRequestCount);
        var log = Assert.Single(
            Services.GetRequiredService<FakeLogCollector>().GetSnapshot(),
            record =>
                record.Level == LogLevel.Error
                && record.StructuredState?.Contains(
                    new("altinn.process.callback.read_failure.outcome", "no_matching_save")
                ) == true
        );
        // The handler's failure is the log's exception, and the message names the command it failed in
        Assert.IsType<DataElementContentConflictException>(log.Exception);
        Assert.Contains(nameof(UncaughtReadCommand), log.Exception.StackTrace, StringComparison.Ordinal);
        Assert.Contains(UncaughtReadCommand.Key, log.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(PlatformHttpException), log.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Replay_WithFormCaching_DoesNotFetchUncachedVersionedForms()
    {
        await Start(new ScriptedTask(Shape.TwoStages), formData: true);
        await CommitAsAnotherRun("""{"kind":"completed"}""");
        DataElement form = Assert.Single(ReadState(_incomingState!).Instance.Data);
        var storage = Services.GetRequiredService<ApiTestStorageMetadata>();

        RunOutcome run = await RunStep(FirstStageIndex, delivered: false, earlierAttemptUnsettled: true);

        Assert.Equal(HttpStatusCode.OK, run.Status);
        Assert.Equal(ProcessStatus.Processing, run.Returned!.Instance.Process!.Status);
        Assert.Equal(form.BlobVersionId, Assert.Single(run.Returned.Instance.Data).BlobVersionId);
        Assert.Empty(run.Returned.FormData);
        Assert.Equal(0, storage.ContentReadCount);
    }

    [Fact]
    public async Task Release_ReplayedWithFormCaching_DoesNotReadFormsAfterReleasingTheInstance()
    {
        await Start(new ScriptedTask(), formData: true);
        var storage = Services.GetRequiredService<ApiTestStorageMetadata>();
        var form = Assert.Single(ReadState(_incomingState!).Instance.Data);
        storage.SetDataElementWithoutBlobVersion(
            new InstanceIdentifier(InstanceOwnerPartyId, _instanceGuid),
            Guid.Parse(form.Id)
        );
        var payload = new AppCallbackPayload
        {
            CommandKey = ReleaseProcessingStatus.Key,
            ExecutionReferenceTime = DateTimeOffset.UnixEpoch,
            WorkflowId = _workflowId,
            StepId = _stepId,
            State = _incomingState,
        };
        RunOutcome committed = await Post(payload);
        RunOutcome followed = await Post(payload with { EarlierAttemptUnsettled = true });

        Assert.Equal(HttpStatusCode.OK, committed.Status);
        Assert.Equal(HttpStatusCode.OK, followed.Status);
        Assert.Equal(ProcessStatus.Idle, followed.Returned!.Instance.Process!.Status);
        Assert.Equal(committed.Returned!.InstanceVersion, followed.Returned.InstanceVersion);
        Assert.Empty(followed.Returned.FormData);
        Assert.Equal(0, storage.ContentReadCount);
    }

    private void ReplaceFileOnNextRead()
    {
        DataElement file = Assert.Single(ReadState(_incomingState!).Instance.Data);
        Services
            .GetRequiredService<ApiTestStorageMetadata>()
            .BumpDataElementBeforeNextContentRead(
                new InstanceIdentifier(InstanceOwnerPartyId, _instanceGuid),
                Guid.Parse(file.Id)
            );
    }

    private sealed class UncaughtReadCommand : IUnitOfWorkCommand
    {
        public const string Key = "ReadsTheFileWithoutCatching";

        public string GetKey() => Key;

        public async Task<WorkflowEngineCommandResult> Execute(UnitOfWorkCommandContext context)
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
        TwoStages,
    }

    private sealed class ScriptedTask(Shape shape = Shape.External) : IServiceTask
    {
        public string Type => ServiceTaskType;

        public bool CarriesAMailbox => shape == Shape.External;

        public Queue<Func<StageContext, Task<ServiceTaskResult>>> Send { get; } = new();

        public Queue<Func<StageContext, Task<ServiceTaskReplyResult>>> Reply { get; } = new();

        public Queue<Func<StageContext, Task<ServiceTaskResult>>> Timeout { get; } = new();

        public Queue<Func<StageContext, Task<ServiceTaskResult>>> Stage { get; } = new();

        public Queue<Func<StageContext, Task<ServiceTaskResult>>> Last { get; } = new();

        public void Sends(string? run, ServiceTaskResult result) => Send.Enqueue(Decides(run, result));

        public void Replies(string? run, ServiceTaskReplyResult result) => Reply.Enqueue(Decides(run, result));

        public void Stages(string? run, ServiceTaskResult result) => Stage.Enqueue(Decides(run, result));

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline)
        {
            if (shape != Shape.External)
            {
                pipeline.Stage(context => Next(Stage)(context));
                if (shape == Shape.TwoStages)
                    pipeline.Stage(context => Next(Last)(context));
                return;
            }

            pipeline
                .ExternalStage(
                    (context, _) => Next(Send)(context),
                    (context, _) => Next(Reply)(context),
                    timeout: TimeSpan.FromDays(3),
                    onTimeout: context => Next(Timeout)(context)
                )
                .Stage(context => Next(Stage)(context));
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

    private EngineEntry AfterWorkflow(string? action) => new(_stepId.ToString(), $"process/next {action}", "");

    // The engine accepts a repeated enqueue only when its fingerprint matches.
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

    private async Task Start(ScriptedTask task, byte[]? file = null, bool formData = false)
    {
        _client = GetRootedClient(
            Org,
            App,
            configureServices: services =>
            {
                services.AddSingleton<IServiceTask>(task);
                services.Configure<AppSettings>(settings => settings.CacheFormDataInWorkflowState = formData);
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
                        (_, _, _, _, state, _, action, idempotencyKey, _) =>
                            _engine.Enqueue(idempotencyKey, $"process/next {action}", state)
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
                commandKeys: [ExecuteServiceTask.Key, UncaughtReadCommand.Key, ReleaseProcessingStatus.Key]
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

        if (formData)
        {
            using var content = new MemoryStream("<Skjema />"u8.ToArray());
            DataElementWithStorageMetadata inserted = await Services
                .GetRequiredService<IDataClientWithStorageMetadata>()
                .InsertBinaryDataWithStorageMetadata(
                    instance.Id,
                    "default",
                    "application/xml",
                    "default.xml",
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

    private Task<RunOutcome> RunStep(
        int itemIndex,
        bool delivered = true,
        Guid? stepId = null,
        bool closed = false,
        bool earlierAttemptUnsettled = false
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
            EarlierAttemptUnsettled = earlierAttemptUnsettled,
        };

        return Post(payload);
    }

    private async Task<RunOutcome> Post(AppCallbackPayload payload)
    {
        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _client!.PostAsync(
            $"{Org}/{App}/instances/{InstanceOwnerPartyId}/{_instanceGuid}/workflow-engine-callbacks/{payload.CommandKey}",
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
        JsonSerializer.Deserialize<WorkflowCallbackState>(Services.OpenCallbackState(state))!;

    private Task<Instance> ReadStoredInstance() =>
        InstanceClientMockSi.ReadJsonFile<Instance>(
            TestData.GetInstancePath(Org, App, InstanceOwnerPartyId, _instanceGuid)
        );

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
            AssertState(ReadState(entry.State));
        }

        Assert.Equal(mailboxClosed, _engine.Closed.Contains(_mailboxId));
        Assert.All(
            runs,
            run =>
            {
                Assert.Equal(HttpStatusCode.OK, run.Status);
                AssertState(run.Returned!);
            }
        );

        void AssertState(WorkflowCallbackState state)
        {
            Assert.Equal(storedRun, state.Instance.DataValues?.GetValueOrDefault(RunKey));
            Assert.Equal(
                _mailboxCarried && !mailboxClosed ? _mailboxId : (Guid?)null,
                state.Mailboxes?.GetValueOrDefault("0")?.Id
            );
        }
    }
}
