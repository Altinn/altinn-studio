using System.Diagnostics;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.Process.ProcessTasks;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine.Commands;

/// <summary>
/// <see cref="ExecuteServiceTask"/> running an action pipeline: the release ending, and who an ending moves the
/// process as. The same compositions as a service task's, told apart only by the step's pipeline id.
/// </summary>
public class ExecuteServiceTaskActionPipelineTests
{
    private static readonly Guid _instanceGuid = new("2b3e9260-24d9-4c0a-8b93-ef2c9c7dcbde");
    private static readonly Guid _mailboxId = new("018f4e00-0000-7000-8000-0000000000aa");
    private static readonly MailboxDeliveryEnvelope _envelope = TestMailboxDeliveryEnvelope.Create();
    private static readonly Actor _workflowActor = new() { UserId = 1337, Language = "nn" };
    private static readonly Actor _sender = new() { UserId = 2001, Language = "en" };

    /// <summary>The external stage is the pipeline's one item: its send and its receive steps carry this index.</summary>
    private const int StageIndex = 0;

    private static void Exchange(
        PipelineBuilder.ServiceTask pipeline,
        ServiceTaskResult send,
        ServiceTaskReplyResult onReply,
        ServiceTaskResult onTimeout
    ) =>
        pipeline.ExternalStage(
            (_, _) => Task.FromResult(send),
            (_, _) => Task.FromResult(onReply),
            timeout: TimeSpan.FromDays(1),
            onTimeout: _ => Task.FromResult(onTimeout)
        );

    private static TestActionPipelineTask ActionPipelineTask(
        ServiceTaskResult? send = null,
        ServiceTaskReplyResult? onReply = null,
        ServiceTaskResult? onTimeout = null
    ) =>
        new(pipeline =>
            Exchange(
                pipeline,
                send ?? ServiceTaskResult.Completed(),
                onReply ?? ServiceTaskResult.EndTask("confirm"),
                onTimeout ?? ServiceTaskResult.EndTask("confirm")
            )
        );

    /// <summary>A service task with the same composition, so only the pipeline id differs.</summary>
    private sealed class ServiceTaskWithTheSameComposition(
        ServiceTaskResult send,
        ServiceTaskReplyResult onReply,
        ServiceTaskResult onTimeout
    ) : IServiceTask
    {
        public string Type => TestActionPipelineTask.TaskType;

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline) => Exchange(pipeline, send, onReply, onTimeout);
    }

    private sealed class StageOnlyServiceTask(ServiceTaskResult result) : IServiceTask
    {
        public string Type => TestActionPipelineTask.TaskType;

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline) => pipeline.Stage(_ => Task.FromResult(result));
    }

    private static ExecuteServiceTask CreateCommand(IProcessTask task, Telemetry? telemetry = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<AppImplementationFactory>();
        if (task is IServiceTask serviceTask)
        {
            services.AddSingleton(serviceTask);
        }
        else
        {
            services.AddSingleton(task);
        }

        return new ExecuteServiceTask(
            services.BuildServiceProvider().GetRequiredService<AppImplementationFactory>(),
            _envelope,
            telemetry
        );
    }

    private static WorkflowEngineCommandContext CreateContext(
        AppCallbackMailbox? mailbox = null,
        WorkflowCallbackStateCarry? carry = null
    )
    {
        var instance = new Instance
        {
            Id = $"1337/{_instanceGuid}",
            Org = "ttd",
            AppId = "ttd/test-app",
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = "Task_Attempt" } },
        };
        var mutator = new Mock<IInstanceDataMutator>();
        mutator.Setup(x => x.Instance).Returns(instance);

        return new WorkflowEngineCommandContext
        {
            AppId = new AppIdentifier("ttd", "test-app"),
            InstanceId = new InstanceIdentifier(1337, _instanceGuid),
            InstanceDataMutator = mutator.Object,
            CancellationToken = CancellationToken.None,
            StateCarry = carry ?? CarryingTheMailbox(),
            Payload = new AppCallbackPayload
            {
                CommandKey = ExecuteServiceTask.Key,
                Actor = _workflowActor,
                ExecutionReferenceTime = new DateTimeOffset(2026, 11, 25, 10, 0, 0, TimeSpan.Zero),
                State = "{}",
                WorkflowId = Guid.NewGuid(),
                StepId = Guid.NewGuid(),
                Mailbox = mailbox,
            },
        };
    }

    private static WorkflowCallbackStateCarry CarryingTheMailbox()
    {
        var carry = new WorkflowCallbackStateCarry();
        carry.RecordMailbox(StageIndex, _mailboxId, new DateTimeOffset(2026, 11, 26, 10, 0, 0, TimeSpan.Zero));
        return carry;
    }

    private static AppCallbackMailbox Delivered(PipelineId pipeline, Actor? sender) =>
        new()
        {
            Id = _mailboxId,
            Seq = 0,
            Delivery = new AppCallbackMailboxDelivery
            {
                IdempotencyKey = "message-1",
                Payload = _envelope.Wrap("{}", _mailboxId, pipeline, "message-1", sender),
                AcceptedAt = new DateTimeOffset(2026, 11, 25, 10, 5, 0, TimeSpan.Zero),
            },
        };

    private static AppCallbackMailbox Closed() =>
        new()
        {
            Id = _mailboxId,
            Seq = 0,
            DisposedReason = MailboxDisposedReason.Deadline,
        };

    private static ExecuteServiceTaskPayload Step(PipelineId pipeline, int itemIndex) =>
        new(pipeline.TaskType, itemIndex, pipeline.Action);

    public static TheoryData<string> Endings => new() { "send", "onReply", "onTimeout" };

    private static (IProcessTask Task, AppCallbackMailbox? Mailbox) Ending(
        string ending,
        PipelineId pipeline,
        ServiceTaskResult result
    )
    {
        bool actionPipeline = pipeline.IsActionPipeline;
        return ending switch
        {
            "send" => (
                actionPipeline
                    ? ActionPipelineTask(send: result)
                    : new ServiceTaskWithTheSameComposition(
                        result,
                        ServiceTaskResult.EndTask(),
                        ServiceTaskResult.EndTask()
                    ),
                null
            ),
            "onReply" => (
                actionPipeline
                    ? ActionPipelineTask(onReply: result)
                    : new ServiceTaskWithTheSameComposition(
                        ServiceTaskResult.Completed(),
                        result,
                        ServiceTaskResult.EndTask()
                    ),
                Delivered(pipeline, sender: null)
            ),
            "onTimeout" => (
                actionPipeline
                    ? ActionPipelineTask(onTimeout: result)
                    : new ServiceTaskWithTheSameComposition(
                        ServiceTaskResult.Completed(),
                        ServiceTaskResult.EndTask(),
                        result
                    ),
                Closed()
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(ending)),
        };
    }

    [Theory]
    [MemberData(nameof(Endings))]
    public async Task Release_ClosesTheAttemptsMailboxAndReleases(string ending)
    {
        PipelineId pipeline = TestActionPipelineTask.Pipeline;
        (IProcessTask task, AppCallbackMailbox? mailbox) = Ending(ending, pipeline, ActionPipelineResult.Release());
        WorkflowCallbackStateCarry carry = CarryingTheMailbox();

        WorkflowEngineCommandResult result = await CreateCommand(task)
            .Execute(CreateContext(mailbox, carry), Step(pipeline, StageIndex));

        var success = Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        Assert.True(success.Release);
        Assert.Null(success.ProcessNextContinuation);
        var close = Assert.IsType<ServiceTaskContinuation.CloseAndEndTask>(success.ServiceTaskContinuation);
        Assert.Equal(_mailboxId, close.MailboxId);
        Assert.Null(carry.FindMailbox(StageIndex));
    }

    [Fact]
    public async Task Release_FromAStage_ReleasesWithoutAMailbox()
    {
        var task = new TestActionPipelineTask(pipeline =>
            pipeline.Stage(_ => Task.FromResult(ActionPipelineResult.Release()))
        );

        WorkflowEngineCommandResult result = await CreateCommand(task)
            .Execute(
                CreateContext(carry: new WorkflowCallbackStateCarry()),
                Step(TestActionPipelineTask.Pipeline, StageIndex)
            );

        var success = Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        Assert.True(success.Release);
        Assert.Null(success.ServiceTaskContinuation);
        Assert.Null(success.ProcessNextContinuation);
    }

    [Theory]
    [MemberData(nameof(Endings))]
    public async Task Release_InAServiceTask_FailsPermanentlyWithNothingClosed(string ending)
    {
        PipelineId pipeline = PipelineId.ServiceTask(TestActionPipelineTask.TaskType);
        (IProcessTask task, AppCallbackMailbox? mailbox) = Ending(ending, pipeline, ActionPipelineResult.Release());
        WorkflowCallbackStateCarry carry = CarryingTheMailbox();

        WorkflowEngineCommandResult result = await CreateCommand(task)
            .Execute(CreateContext(mailbox, carry), Step(pipeline, StageIndex));

        var failed = Assert.IsType<FailedWorkflowEngineCommandResult>(result);
        Assert.True(failed.NonRetryable);
        Assert.Equal("ReleaseOutsideActionPipeline", failed.ExceptionType);
        Assert.NotNull(carry.FindMailbox(StageIndex));
    }

    [Fact]
    public async Task Release_FromAServiceTasksStage_FailsPermanently()
    {
        var task = new StageOnlyServiceTask(ActionPipelineResult.Release());

        WorkflowEngineCommandResult result = await CreateCommand(task)
            .Execute(CreateContext(), Step(PipelineId.ServiceTask(TestActionPipelineTask.TaskType), StageIndex));

        var failed = Assert.IsType<FailedWorkflowEngineCommandResult>(result);
        Assert.True(failed.NonRetryable);
        Assert.Equal("ReleaseOutsideActionPipeline", failed.ExceptionType);
    }

    [Fact]
    public async Task EndTask_FromAReplyWithASender_MovesTheProcessAsTheSender()
    {
        PipelineId pipeline = TestActionPipelineTask.Pipeline;

        WorkflowEngineCommandResult result = await CreateCommand(ActionPipelineTask())
            .Execute(CreateContext(Delivered(pipeline, _sender)), Step(pipeline, StageIndex));

        var success = Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        Assert.Equal(new ProcessNextContinuation("confirm", _sender), success.ProcessNextContinuation);
    }

    [Fact]
    public async Task Completed_FromTheLastItemsReplyWithASender_MovesTheProcessAsTheSender()
    {
        PipelineId pipeline = TestActionPipelineTask.Pipeline;

        WorkflowEngineCommandResult result = await CreateCommand(
                ActionPipelineTask(onReply: ServiceTaskReplyResult.Completed())
            )
            .Execute(CreateContext(Delivered(pipeline, _sender)), Step(pipeline, StageIndex));

        var success = Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        Assert.Equal(new ProcessNextContinuation(Action: null, _sender), success.ProcessNextContinuation);
    }

    [Fact]
    public async Task EndTask_FromAReplyWithoutASender_MovesTheProcessAsTheServiceOwnerInTheWorkflowActorsLanguage()
    {
        PipelineId pipeline = TestActionPipelineTask.Pipeline;

        WorkflowEngineCommandResult result = await CreateCommand(ActionPipelineTask())
            .Execute(CreateContext(Delivered(pipeline, sender: null)), Step(pipeline, StageIndex));

        var success = Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        Assert.Equal(
            new ProcessNextContinuation("confirm", new Actor { OrgId = "ttd", Language = "nn" }),
            success.ProcessNextContinuation
        );
    }

    [Fact]
    public async Task EndTask_FromOnTimeout_MovesTheProcessAsTheServiceOwnerInTheWorkflowActorsLanguage()
    {
        WorkflowEngineCommandResult result = await CreateCommand(ActionPipelineTask())
            .Execute(CreateContext(Closed()), Step(TestActionPipelineTask.Pipeline, StageIndex));

        var success = Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        Assert.Equal(
            new ProcessNextContinuation("confirm", new Actor { OrgId = "ttd", Language = "nn" }),
            success.ProcessNextContinuation
        );
    }

    [Fact]
    public async Task EndTask_FromTheSend_MovesTheProcessAsTheWorkflowActor()
    {
        var task = ActionPipelineTask(send: ServiceTaskResult.EndTask("confirm"));

        WorkflowEngineCommandResult result = await CreateCommand(task)
            .Execute(CreateContext(), Step(TestActionPipelineTask.Pipeline, StageIndex));

        var success = Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        Assert.Equal(new ProcessNextContinuation("confirm", Actor: null), success.ProcessNextContinuation);
    }

    [Fact]
    public async Task EndTask_FromAServiceTaskReplyWithASender_MovesTheProcessAsTheWorkflowActor()
    {
        PipelineId pipeline = PipelineId.ServiceTask(TestActionPipelineTask.TaskType);
        var task = new ServiceTaskWithTheSameComposition(
            ServiceTaskResult.Completed(),
            ServiceTaskResult.EndTask("confirm"),
            ServiceTaskResult.EndTask()
        );

        WorkflowEngineCommandResult result = await CreateCommand(task)
            .Execute(CreateContext(Delivered(pipeline, _sender)), Step(pipeline, StageIndex));

        var success = Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        Assert.Equal(new ProcessNextContinuation("confirm", Actor: null), success.ProcessNextContinuation);
    }

    [Fact]
    public async Task Execute_StepNamingAnActionThatDoesNotStartThePipeline_FindsNoPipeline()
    {
        var task = new TestActionPipelineTask(pipeline =>
            pipeline.Stage(_ => Task.FromResult(ServiceTaskResult.EndTask()))
        );

        WorkflowEngineCommandResult result = await CreateCommand(task)
            .Execute(
                CreateContext(),
                Step(PipelineId.ActionPipeline(TestActionPipelineTask.TaskType, "confirm"), StageIndex)
            );

        var failed = Assert.IsType<FailedWorkflowEngineCommandResult>(result);
        Assert.Contains("is not registered", failed.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Execute_TagsTheActionPipelinesActionOnTheActivity()
    {
        using var telemetry = new TelemetrySink();
        var task = new TestActionPipelineTask(pipeline =>
            pipeline.Stage(_ => Task.FromResult(ServiceTaskResult.EndTask()))
        );

        await CreateCommand(task, telemetry.Object)
            .Execute(CreateContext(), Step(TestActionPipelineTask.Pipeline, StageIndex));

        Activity activity = Assert.Single(telemetry.CapturedActivities);
        Assert.Equal(TestActionPipelineTask.TaskType, activity.GetTagItem("process.service.task.type"));
        Assert.Equal(TestActionPipelineTask.Action, activity.GetTagItem("process.action"));
    }
}
