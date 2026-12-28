using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

public sealed partial class PreviewPipelinesTests
{
    [Fact]
    public async Task ResultTypesAndFactories_OfEachKindOfStep_AreTheCurrentOnes_AndLifecycleStagesKeepTheirs()
    {
        const string path = "App/logic/ResultsTask.cs";
        var run = await Run(
            AppWith(
                path,
                """
                public class ResultsTask : IServiceTask
                {
                    public string Type => "results";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                        pipeline
                            .Stage(Prepare)
                            .Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var first)
                            .HandleReplies(first, OnReceipt, OnGone)
                            .Stage(SendFinal, new MailboxOptions { Timeout = TimeSpan.FromDays(2) }, out var second)
                            .ConcludeOnReplies(second, OnVerdict, OnNoVerdict);

                    public ProcessTaskPipeline DefineEnd(PipelineBuilder pipeline) => pipeline.Stage(Cleanup).Build();

                    private async Task<StageResult> Prepare(StageContext context)
                    {
                        await Task.Yield();
                        StageResult result = StageResult.Completed();
                        return result;
                    }

                    private Task<StageResult> Cleanup(StageContext context) => Task.FromResult(StageResult.Completed());

                    private Task<ServiceTaskOpeningStageResult> Send(StageContext context, ServiceTaskMailbox mailbox) =>
                        Task.FromResult(
                            mailbox.Id == Guid.Empty
                                ? ServiceTaskOpeningStageResult.Conclude(ServiceTaskResult.Success("reject"))
                                : ServiceTaskOpeningStageResult.Completed()
                        );

                    private async Task<ServiceTaskOpeningStageResult> SendFinal(StageContext context, ServiceTaskMailbox mailbox)
                    {
                        await Task.Yield();
                        return ServiceTaskOpeningStageResult.Conclude(ServiceTaskResult.FailedPermanent("Not sent."));
                    }

                    private Task<StageExchangeResult> OnReceipt(StageContext context, ServiceTaskReply reply) => Answer(reply);

                    private static Task<StageExchangeResult> Answer(ServiceTaskReply reply) =>
                        reply.Payload == "ack"
                            ? Task.FromResult<StageExchangeResult>(StageExchangeResult.AwaitNextReply())
                            : Task.FromResult<StageExchangeResult>(StageResult.Completed());

                    private Task<StageResult> OnGone(StageContext context, MailboxClosedReason reason) =>
                        Task.FromResult(StageResult.FailedPermanent("Gone."));

                    private async Task<ServiceTaskExchangeResult> OnVerdict(StageContext context, ServiceTaskReply reply)
                    {
                        await Task.Yield();
                        if (reply.Payload == "wait")
                            return ServiceTaskExchangeResult.AwaitNextReply();
                        return ServiceTaskResult.Success(reply.Payload);
                    }

                    private Task<ServiceTaskResult> OnNoVerdict(StageContext context, MailboxClosedReason reason) =>
                        Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
                }
                """
            )
        );

        Assert.Empty(Manual(run));
        AssertCompilesAgainstCurrent(run);
        var migrated = ReadMigrated(run, path);
        Assert.Contains(
            "        pipeline\n"
                + "            .Stage(Prepare)\n"
                + "            .ExternalStage(Send, OnReceipt, timeout: TimeSpan.FromDays(1), onTimeout: OnGone)\n"
                + "            .ExternalStage(SendFinal, OnVerdict, timeout: TimeSpan.FromDays(2), onTimeout: OnNoVerdict);\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    private async Task<ServiceTaskResult> Prepare(StageContext context)\n"
                + "    {\n"
                + "        await Task.Yield();\n"
                + "        ServiceTaskResult result = ServiceTaskResult.Completed();\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    private Task<StageResult> Cleanup(StageContext context) => Task.FromResult(StageResult.Completed());\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    private Task<ServiceTaskResult> Send(StageContext context, ReplyAddress mailbox) =>\n"
                + "        Task.FromResult(\n"
                + "            mailbox.Id == Guid.Empty\n"
                + "                ? ServiceTaskResult.EndTask(\"reject\")\n"
                + "                : ServiceTaskResult.Completed()\n"
                + "        );\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "        return ServiceTaskResult.FailedPermanent(\"Not sent.\");\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    private Task<ServiceTaskReplyResult> OnReceipt(StageContext context, ServiceTaskReply reply) => "
                + "Answer(reply);\n"
                + "\n"
                + "    private static Task<ServiceTaskReplyResult> Answer(ServiceTaskReply reply) =>\n"
                + "        reply.Payload == \"ack\"\n"
                + "            ? Task.FromResult<ServiceTaskReplyResult>(ServiceTaskReplyResult.AwaitNextReply())\n"
                + "            : Task.FromResult<ServiceTaskReplyResult>(ServiceTaskReplyResult.Completed());\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    private Task<ServiceTaskResult> OnGone(StageContext context) =>\n"
                + "        Task.FromResult(ServiceTaskResult.FailedPermanent(\"Gone.\"));\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    private async Task<ServiceTaskReplyResult> OnVerdict(StageContext context, ServiceTaskReply reply)\n"
                + "    {\n"
                + "        await Task.Yield();\n"
                + "        if (reply.Payload == \"wait\")\n"
                + "            return ServiceTaskReplyResult.AwaitNextReply();\n"
                + "        return ServiceTaskResult.EndTask(reply.Payload);\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    private Task<ServiceTaskResult> OnNoVerdict(StageContext context) =>\n"
                + "        Task.FromResult<ServiceTaskResult>(ServiceTaskResult.EndTask());\n",
            migrated,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task LambdaSteps_GetTheirKindsResultTypes()
    {
        const string path = "App/logic/LambdaStages.cs";
        var run = await Run(
            AppWith(
                path,
                """
                public class LambdaStagesTask : IServiceTask
                {
                    public string Type => "lambdaStages";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                        pipeline
                            .Stage(async Task<StageResult> (context) =>
                            {
                                await Task.Yield();
                                return StageResult.Completed();
                            })
                            .Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var handle)
                            .HandleReplies(
                                handle,
                                static (context, reply) => Task.FromResult<StageExchangeResult>(StageResult.Completed()),
                                static (context, reason) => Task.FromResult(StageResult.Completed())
                            )
                            .Finally(static context => Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success()));

                    public ProcessTaskPipeline DefineStart(PipelineBuilder pipeline) =>
                        pipeline.Stage(static context => Task.FromResult(StageResult.Completed())).Build();

                    private static Task<ServiceTaskOpeningStageResult> Send(StageContext context, ServiceTaskMailbox mailbox) =>
                        Task.FromResult(ServiceTaskOpeningStageResult.Completed());
                }
                """
            )
        );

        Assert.Empty(Manual(run));
        AssertCompilesAgainstCurrent(run);
        var migrated = ReadMigrated(run, path);
        Assert.Contains(
            "            .Stage(async Task<ServiceTaskResult> (context) =>\n"
                + "            {\n"
                + "                await Task.Yield();\n"
                + "                return ServiceTaskResult.Completed();\n"
                + "            })\n"
                + "            .ExternalStage(\n"
                + "                Send,\n"
                + "                static (context, reply) => Task.FromResult<ServiceTaskReplyResult>(ServiceTaskReplyResult.Completed()),\n"
                + "                timeout: TimeSpan.FromDays(1),\n"
                + "                onTimeout: static context => Task.FromResult(ServiceTaskResult.Completed())\n"
                + "            )\n"
                + "            .Stage(static context => Task.FromResult<ServiceTaskResult>(ServiceTaskResult.EndTask()));\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "        pipeline.Stage(static context => Task.FromResult(StageResult.Completed()));\n",
            migrated,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task StepMethod_UsedElsewhereOrByALifecycleStage_IsReported_AndTheCompositionRewritten()
    {
        const string path = "App/logic/SharedStages.cs";
        var run = await Run(
            AppWith(
                path,
                $$"""
                public class LifecycleTooTask : IServiceTask
                {
                    public string Type => "lifecycleToo";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) => pipeline.Stage(Archive).Finally(Done);

                    public ProcessTaskPipeline DefineEnd(PipelineBuilder pipeline) => pipeline.Stage(Archive).Build();

                {{StageMethods}}
                }

                public class CalledTask : IServiceTask
                {
                    public string Type => "called";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) => pipeline.Stage(Check).Finally(Done);

                    public Task<StageResult> Check(StageContext context) => Task.FromResult(StageResult.Completed());

                    public bool IsChecked(StageContext context) => Check(context).IsCompleted;

                {{StageMethods}}
                }

                public class FieldTask : IServiceTask
                {
                    private readonly Func<StageContext, Task<StageResult>> _work = static context =>
                        Task.FromResult(StageResult.Completed());

                    public string Type => "field";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) => pipeline.Stage(_work).Finally(Done);

                {{StageMethods}}
                }
                """
            )
        );

        var migrated = ReadMigrated(run, path);
        Assert.Contains(
            "    public void DefineExecute(PipelineBuilder.ServiceTask pipeline) => pipeline.Stage(Archive).Stage(Done);\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Collection(
            Manual(run),
            lifecycle =>
                Assert.StartsWith(
                    "App/logic/SharedStages.cs:14: LifecycleTooTask.Archive is a stage and is also "
                        + "used at App/logic/SharedStages.cs:12, where the upgrade cannot follow "
                        + "it, so its result type and parameters were not rewritten. Give the stage a method of its own that returns "
                        + "Task<ServiceTaskResult>.",
                    lifecycle,
                    StringComparison.Ordinal
                ),
            called =>
                Assert.Contains("CalledTask.Check is a stage and is also used at", called, StringComparison.Ordinal),
            field =>
                Assert.StartsWith(
                    "App/logic/SharedStages.cs:43: the stage passed here is not a lambda or a method "
                        + "the upgrade can find in the app, so it was not changed. A stage returns Task<ServiceTaskResult>.",
                    field,
                    StringComparison.Ordinal
                )
        );
    }

    [Fact]
    public async Task RenamedTypesAndMembers_AreRenamedWhereverTheyStand()
    {
        const string path = "App/logic/ReplyEndpoint.cs";
        var run = await Run(
            AppWith(
                path,
                """
                public sealed class ReplyEndpoint(IServiceTaskReplyForwarder forwarder)
                {
                    public async Task<string> Forward(Guid id, string payload)
                    {
                        try
                        {
                            await forwarder.ForwardReply(mailboxId: id, serviceTaskType: "archive", payload: payload, idempotencyKey: "key");
                            return "ok";
                        }
                        catch (ServiceTaskReplyForwardException ex) when (ex.Outcome == ServiceTaskReplyForwardOutcome.MailboxFull)
                        {
                            return $"full: {ex.MailboxId}";
                        }
                        catch (Exception ex) when (ex is ServiceTaskReplyForwardException { MailboxId: var mailbox })
                        {
                            return $"failed: {mailbox}";
                        }
                    }

                    public static Task<ServiceTaskResult> Publish(ServiceTaskMailbox mailbox) =>
                        Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success("published"));
                }
                """
            )
        );

        Assert.Empty(Manual(run));
        Assert.Equal(
            "App/logic/ReplyEndpoint.cs: ForwardReply's mailboxId is replyAddressId, ServiceTaskMailbox is ReplyAddress, "
                + "ServiceTaskReplyForwardException.MailboxId is ReplyAddressId, ServiceTaskReplyForwardOutcome.MailboxFull "
                + "is TooManyReplies, ServiceTaskResult.Success is EndTask, as the current API names them.",
            Assert.Single(Changed(run))
        );
        AssertCompilesAgainstCurrent(run);
        var migrated = ReadMigrated(run, path);
        Assert.Contains(
            "forwarder.ForwardReply(replyAddressId: id, serviceTaskType:",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains("ServiceTaskReplyForwardOutcome.TooManyReplies)", migrated, StringComparison.Ordinal);
        Assert.Contains("return $\"full: {ex.ReplyAddressId}\";", migrated, StringComparison.Ordinal);
        Assert.Contains(
            "ex is ServiceTaskReplyForwardException { ReplyAddressId: var mailbox }",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "public static Task<ServiceTaskResult> Publish(ReplyAddress mailbox) =>",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains("ServiceTaskResult.EndTask(\"published\")", migrated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ForwardReplyOfTheAppsOwn_KeepsItsMailboxIdArgument()
    {
        const string path = "App/logic/Relay.cs";
        var original = Source(
            """
            public sealed class Relay
            {
                public Task Forward(Guid id) => ForwardReply(mailboxId: id, payload: "{}");

                private Task ForwardReply(Guid mailboxId, string payload) => Task.CompletedTask;
            }
            """
        );

        var run = await Run(TestApp.Empty().WithFile(path, original));

        Assert.Empty(Changed(run));
        Assert.Equal(original, run.Text(path));
        AssertCompilesAgainstCurrent(run);
    }

    [Fact]
    public async Task MailboxIdOfTheAppsOwnType_BesideTheForwardException_IsNotReported()
    {
        var run = await Run(
            AppWith(
                "App/logic/Relay.cs",
                """
                public sealed record StoredReply(Guid MailboxId, string Payload);

                public sealed class Relay(IServiceTaskReplyForwarder forwarder)
                {
                    public async Task Forward(StoredReply stored)
                    {
                        try
                        {
                            await forwarder.ForwardReply(stored.MailboxId, "archive", stored.Payload, "key");
                        }
                        catch (ServiceTaskReplyForwardException e) when (e.Outcome == ServiceTaskReplyForwardOutcome.Unroutable) { }
                    }
                }
                """
            )
        );
        var again = await Run(run.Result);

        Assert.Empty(run.Step(Id).Findings);
        Assert.Empty(again.Step(Id).Findings);
    }

    [Fact]
    public async Task SuccessHeldAsItsOwnType_IsReportedOrStillCompiles()
    {
        var run = await Run(
            AppWith(
                "App/logic/HeldTask.cs",
                """
                public class HeldTask : IServiceTask
                {
                    public string Type => "held";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) => pipeline.Finally(Done);

                    private Task<ServiceTaskResult> Done(StageContext context)
                    {
                        var result = ServiceTaskResult.Success("reject");
                        Console.WriteLine($"Ending the task with {result.Action}.");
                        return Task.FromResult<ServiceTaskResult>(result);
                    }
                }
                """
            )
        );

        var errors = CompileErrors(run);
        Assert.True(
            errors.Count == 0 || Manual(run).Count > 0,
            "Reported done without a to-do, but the migrated app does not compile:\n" + string.Join("\n", errors)
        );
    }

    [Fact]
    public async Task SuccessHeldAsItsOwnType_IsReportedAtItsLine_AndPassedOnAsTheBase_IsRenamed()
    {
        const string path = "App/logic/HeldTask.cs";
        var run = await Run(
            AppWith(
                path,
                """
                public class HeldTask : IServiceTask
                {
                    public string Type => "held";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) => pipeline.Finally(Done);

                    private Task<ServiceTaskResult> Done(StageContext context)
                    {
                        var result = ServiceTaskResult.Success("reject");
                        Console.WriteLine(ServiceTaskResult.Success().Action);
                        return result.Action is null
                            ? Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success("accept"))
                            : Task.FromResult<ServiceTaskResult>(result);
                    }
                }
                """
            )
        );

        Assert.Equal(
            [
                $"{path}:14: ServiceTaskResult.Success returned the SuccessfulServiceTaskResult this code holds, so it "
                    + "was left as it is. ServiceTaskResult.EndTask returns a ServiceTaskResult: keep what you read from "
                    + "the result in a variable of its own.",
                $"{path}:15: ServiceTaskResult.Success returned the SuccessfulServiceTaskResult this code holds, so it "
                    + "was left as it is. ServiceTaskResult.EndTask returns a ServiceTaskResult: keep what you read from "
                    + "the result in a variable of its own.",
            ],
            Manual(run)
        );
        var migrated = ReadMigrated(run, path);
        Assert.Contains("var result = ServiceTaskResult.Success(\"reject\");", migrated, StringComparison.Ordinal);
        Assert.Contains("Console.WriteLine(ServiceTaskResult.Success().Action);", migrated, StringComparison.Ordinal);
        Assert.Contains(
            "Task.FromResult<ServiceTaskResult>(ServiceTaskResult.EndTask(\"accept\"))",
            migrated,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ResultCasesNamedInCode_AreReportedAtTheirLines_AndLeftAsTheyAre()
    {
        const string path = "App/logic/NamedResults.cs";
        var run = await Run(
            AppWith(
                path,
                """
                public static class NamedResults
                {
                    public static ServiceTaskResult Reject() => new SuccessfulServiceTaskResult { Action = "reject" };

                    public static bool Rejected(ServiceTaskResult result) =>
                        result is SuccessfulServiceTaskResult { Action: "reject" };

                    public static bool Waits(object result) => result is StageAwaitNextReplyResult;

                    public static bool Failed(ServiceTaskResult result) => result is FailedServiceTaskResult;

                    public static bool Deferred(ServiceTaskResult result) => result is DeferredServiceTaskResult { Reason: null };

                    public static ServiceTaskResult Later() => new DeferredServiceTaskResult { Delay = TimeSpan.FromMinutes(1) };

                    public static string Message(ServiceTaskResult result)
                    {
                        FailedServiceTaskResult failed = ServiceTaskResult.FailedPermanent("No archive");
                        return failed.ErrorMessage;
                    }
                }
                """
            )
        );

        const string ended =
            "SuccessfulServiceTaskResult was removed. Create the result with ServiceTaskResult.EndTask(action), and "
            + "compare results by value, as in result == ServiceTaskResult.EndTask(\"reject\").";
        Assert.Equal(
            [
                $"{path}:8: {ended}",
                $"{path}:11: {ended}",
                $"{path}:13: StageAwaitNextReplyResult was removed. A reply handler returns "
                    + "ServiceTaskReplyResult.AwaitNextReply(), and results compare by value, as in "
                    + "result == ServiceTaskReplyResult.AwaitNextReply().",
                $"{path}:19: if this creates or holds a DeferredServiceTaskResult, it has no public constructor now. "
                    + "Create it with ServiceTaskResult.Defer, and hold it as ServiceTaskResult.",
                $"{path}:23: if this creates or holds a FailedServiceTaskResult, it has no public constructor now. "
                    + "Create it with ServiceTaskResult.FailedPermanent or FailedRetryable, and hold it as "
                    + "ServiceTaskResult.",
            ],
            Manual(run)
        );
        var migrated = ReadMigrated(run, path);
        Assert.Contains(
            "=> new SuccessfulServiceTaskResult { Action = \"reject\" };",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "result is SuccessfulServiceTaskResult { Action: \"reject\" };",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains("result is StageAwaitNextReplyResult;", migrated, StringComparison.Ordinal);
        Assert.Contains("result is FailedServiceTaskResult;", migrated, StringComparison.Ordinal);
        Assert.Contains(
            "FailedServiceTaskResult failed = ServiceTaskResult.FailedPermanent(\"No archive\");",
            migrated,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task HandlerResultCasesCreatedOrHeld_AreReportedAtTheirLines_AndTypeTestsAreLeft()
    {
        const string path = "App/logic/EndingHandler.cs";
        var run = await Run(
            AppWith(
                path,
                """
                public static class EndingHandler
                {
                    public static HandlerResult Done() => new SuccessfulHandlerResult();

                    public static bool Failed(HandlerResult result) => result is FailedHandlerResult { ErrorMessage: not "" };

                    public static HandlerResult Ok() => HandlerResult.Success();

                    public static string Message()
                    {
                        FailedHandlerResult failed = HandlerResult.FailedPermanent("No archive");
                        return failed.ErrorMessage;
                    }
                }
                """
            )
        );

        Assert.Equal(
            [
                $"{path}:8: if this creates or holds a SuccessfulHandlerResult, it has no public constructor now. "
                    + "Create it with HandlerResult.Success(), and hold it as HandlerResult.",
                $"{path}:16: if this creates or holds a FailedHandlerResult, it has no public constructor now. "
                    + "Create it with HandlerResult.FailedPermanent or FailedRetryable, and hold it as HandlerResult.",
            ],
            Manual(run)
        );
        var migrated = ReadMigrated(run, path);
        Assert.Contains("=> new SuccessfulHandlerResult();", migrated, StringComparison.Ordinal);
        Assert.Contains(
            "public static HandlerResult Ok() => HandlerResult.Success();",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "result is FailedHandlerResult { ErrorMessage: not \"\" };",
            migrated,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task MailboxIdInAPropertyPattern_OnTheForwardException_IsRenamed()
    {
        const string path = "App/logic/Relay.cs";
        var run = await Run(
            AppWith(
                path,
                """
                public sealed class Relay(IServiceTaskReplyForwarder forwarder)
                {
                    public async Task<string> Forward(Guid id)
                    {
                        try
                        {
                            await forwarder.ForwardReply(id, "archive", "{}", "key");
                            return "ok";
                        }
                        catch (ServiceTaskReplyForwardException e) when (e is { MailboxId: var failed } and { Outcome: ServiceTaskReplyForwardOutcome.Unroutable })
                        {
                            return $"unroutable: {failed}";
                        }
                        catch (ServiceTaskReplyForwardException e)
                        {
                            return e switch
                            {
                                { MailboxId: var full, Outcome: ServiceTaskReplyForwardOutcome.MailboxFull } => $"full: {full}",
                                _ => "failed",
                            };
                        }
                    }
                }
                """
            )
        );

        Assert.Empty(Manual(run));
        AssertCompilesAgainstCurrent(run);
        var migrated = ReadMigrated(run, path);
        Assert.Contains("when (e is { ReplyAddressId: var failed } and {", migrated, StringComparison.Ordinal);
        Assert.Contains(
            "{ ReplyAddressId: var full, Outcome: ServiceTaskReplyForwardOutcome.TooManyReplies } =>",
            migrated,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ForwardExceptionAndForwarder_TheUpgradeCannotPlaceWithoutACompilation_AreReported()
    {
        const string path = "App/logic/Relay.cs";
        var run = await Run(
            AppWith(
                path,
                """
                public static class Relay
                {
                    public static IServiceTaskReplyForwarder Forwarder() => throw new NotImplementedException();

                    public static ServiceTaskReplyForwardException Failure() => throw new NotImplementedException();

                    public static Task Forward(Guid id) => Forwarder().ForwardReply(mailboxId: id, "archive", "{}", "key");

                    public static Guid Failed() => Failure() is { MailboxId: var id } ? id : Failure().MailboxId;
                }
                """
            )
        );

        Assert.Empty(Changed(run));
        Assert.Equal(
            [
                $"{path}:12: if this calls IServiceTaskReplyForwarder.ForwardReply, its mailboxId: is replyAddressId: now.",
                $"{path}:14: if this reads ServiceTaskReplyForwardException.MailboxId, it is ReplyAddressId now.",
            ],
            Manual(run)
        );
    }

    [Fact]
    public async Task StepMethod_ThatSharesItsSignature_IsReported_AndLeftAsItIs()
    {
        const string path = "App/logic/ArchiveTasks.cs";
        var run = await Run(
            AppWith(
                path,
                """
                public interface IArchiveSteps
                {
                    Task<StageResult> Archive(StageContext context);
                }

                public class ArchiveTask : IServiceTask, IArchiveSteps
                {
                    public string Type => "archive";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                        pipeline
                            .Stage(Archive)
                            .Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var handle)
                            .ConcludeOnReplies(handle, OnAnswer, OnTimeout);

                    public Task<StageResult> Archive(StageContext context) => Task.FromResult(StageResult.Completed());

                    protected virtual Task<ServiceTaskResult> OnTimeout(StageContext context, MailboxClosedReason reason) =>
                        Task.FromResult<ServiceTaskResult>(ServiceTaskResult.FailedPermanent("No answer."));

                    private Task<ServiceTaskOpeningStageResult> Send(StageContext context, ServiceTaskMailbox mailbox) =>
                        Task.FromResult(ServiceTaskOpeningStageResult.Completed());

                    private Task<ServiceTaskExchangeResult> OnAnswer(StageContext context, ServiceTaskReply reply) =>
                        Task.FromResult<ServiceTaskExchangeResult>(ServiceTaskResult.Success());
                }

                public class PatientArchiveTask : ArchiveTask
                {
                    protected override Task<ServiceTaskResult> OnTimeout(StageContext context, MailboxClosedReason reason) =>
                        Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Defer(TimeSpan.FromDays(1)));
                }
                """
            )
        );

        Assert.Contains(
            $"{path}:20: ArchiveTask.Archive shares its signature with IArchiveSteps, which its type implements, so "
                + "its result type and parameters were not rewritten. Make it, and each method that shares its "
                + "signature, a method that returns Task<ServiceTaskResult>.",
            Manual(run)
        );
        Assert.Contains(
            Manual(run),
            todo =>
                todo.StartsWith(
                    $"{path}:22: ArchiveTask.OnTimeout shares its signature with its override at {path}:34, so",
                    StringComparison.Ordinal
                )
        );
        var migrated = ReadMigrated(run, path);
        Assert.Contains(
            "public Task<StageResult> Archive(StageContext context) =>",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "protected virtual Task<ServiceTaskResult> OnTimeout(StageContext context, MailboxClosedReason reason) =>",
            migrated,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("partial")]
    [InlineData("inherited")]
    public async Task StepMethod_ThatImplementsAnInterfaceNotOnItsOwnDeclaration_IsReportedOrStillCompiles(string how)
    {
        string declarations =
            how == "partial"
                ? """
                    public interface IArchiveSteps
                    {
                        Task<StageResult> Archive(StageContext context);
                    }

                    public partial class ArchiveTask : IArchiveSteps { }

                    public partial class ArchiveTask : IServiceTask
                    """
                : """
                    public interface IArchiveSteps
                    {
                        Task<StageResult> Archive(StageContext context);
                    }

                    public interface IPatientArchiveSteps : IArchiveSteps { }

                    public class ArchiveTask : IServiceTask, IPatientArchiveSteps
                    """;
        var run = await Run(
            AppWith(
                "App/logic/ArchiveTasks.cs",
                declarations
                    + """

                    {
                        public string Type => "archive";

                        public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                            pipeline.Stage(Archive).Finally(Done);

                        public Task<StageResult> Archive(StageContext context) => Task.FromResult(StageResult.Completed());

                        private Task<ServiceTaskResult> Done(StageContext context) =>
                            Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
                    }
                    """
            )
        );

        bool reported = Manual(run).Any(static todo => todo.Contains("ArchiveTask.Archive", StringComparison.Ordinal));
        if (!reported)
            AssertCompilesAgainstCurrent(run);
    }

    [Fact]
    public async Task PreviewApiLeftAnywhere_IsReportedWithItsFileAndLine()
    {
        const string path = "App/logic/Mailboxes.cs";
        var run = await Run(
            AppWith(
                path,
                """
                public static class Mailboxes
                {
                    public static readonly MailboxOptions Long = new() { Timeout = TimeSpan.FromDays(7) };

                    public static Task<StageExchangeResult> Ignore(ServiceTaskReply reply) =>
                        Task.FromResult<StageExchangeResult>(StageExchangeResult.AwaitNextReply());

                    public static string Describe(MailboxClosedReason reason) => reason.ToString();

                    public static bool Opened(object result) => result is ServiceTaskOpeningStageResult;
                #if DEBUG
                    public static ServiceTaskPipeline? Last;
                #endif
                }
                """
            )
        );

        Assert.Empty(Changed(run));
        Assert.Equal(
            [
                $"{path}:8: MailboxOptions was removed. Give ExternalStage the timeout as timeout:.",
                $"{path}:10: StageExchangeResult was removed. A reply handler returns ServiceTaskReplyResult.",
                $"{path}:11: StageExchangeResult was removed. A reply handler returns ServiceTaskReplyResult.",
                $"{path}:13: MailboxClosedReason was removed. onTimeout takes only the StageContext, and runs when the "
                    + "timeout passes.",
                $"{path}:15: ServiceTaskOpeningStageResult was removed. A send returns ServiceTaskResult, and returns "
                    + "the result itself where it returned Conclude(result).",
                $"{path}:17: ServiceTaskPipeline was removed. DefineExecute returns nothing, and a method that composes "
                    + "part of it returns PipelineBuilder.ServiceTask.",
            ],
            Manual(run)
        );
    }

    [Fact]
    public async Task RenamedApiInDisabledCode_IsReported_AndTheMethodItIsInLeftAsItIs()
    {
        const string path = "App/logic/DisabledTask.cs";
        var original = Source(
            """
            public class DisabledTask : IServiceTask
            {
                public string Type => "disabled";

                public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline)
                {
            #if NEVER
                    Console.WriteLine(ServiceTaskResult.Success());
            #endif
                    return pipeline.Finally(Done);
                }

                private Task<ServiceTaskResult> Done(StageContext context) =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult.FailedPermanent("No."));
            #if NEVER
                private static Task<ServiceTaskResult> Publish(ServiceTaskMailbox mailbox) =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult . Success());
            #endif
            }
            """
        );

        var run = await Run(TestApp.Empty().WithFile(path, original));

        Assert.Empty(Changed(run));
        Assert.Equal(original, run.Text(path));
        Assert.Equal(
            [
                $"{path}:10: DisabledTask.DefineExecute has code disabled by a preprocessor directive at line 13 that "
                    + "names the previews' pipeline API, so it was left as it is. Make it take a "
                    + "PipelineBuilder.ServiceTask and compose a stage with Stage and a send with its reply handler with "
                    + "ExternalStage, as in public void DefineExecute(PipelineBuilder.ServiceTask pipeline) => "
                    + "pipeline.ExternalStage(Send, OnReply, timeout: TimeSpan.FromDays(7), onTimeout: OnTimeout)"
                    + ".Stage(Archive);",
                $"{path}:21: ServiceTaskMailbox is ReplyAddress now. Rename it in this code, which a preprocessor "
                    + "directive disables.",
                $"{path}:22: ServiceTaskResult.Success is EndTask now. Rename it in this code, which a preprocessor "
                    + "directive disables.",
            ],
            Manual(run)
        );
    }

    [Fact]
    public async Task RunningAgain_AfterReportedSteps_ChangesNothing_AndReportsNothingNew()
    {
        const string path = "App/logic/ReportedSteps.cs";
        var first = await Run(
            AppWith(
                path,
                $$"""
                public class ReasonTask : IServiceTask
                {
                    public string Type => "reason";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                        pipeline.Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var handle).ConcludeOnReplies(handle, OnAnswer, OnClosed);

                    private Task<ServiceTaskResult> OnClosed(StageContext context, MailboxClosedReason reason) =>
                        Task.FromResult<ServiceTaskResult>(ServiceTaskResult.FailedPermanent($"Closed: {reason}."));

                    private Task<ServiceTaskOpeningStageResult> Send(StageContext context, ServiceTaskMailbox mailbox) =>
                        Task.FromResult(ServiceTaskOpeningStageResult.Completed());

                    private Task<ServiceTaskExchangeResult> OnAnswer(StageContext context, ServiceTaskReply reply) =>
                        OnAnswerToo(context, reply);

                    private Task<ServiceTaskExchangeResult> OnAnswerToo(StageContext context, ServiceTaskReply reply) =>
                        Task.FromResult<ServiceTaskExchangeResult>(ServiceTaskResult.Success());

                    public Task<ServiceTaskExchangeResult> Answer(ServiceTaskReply reply) => OnAnswerToo(new StageContext(), reply);
                }

                public class UpfrontTask : IServiceTask
                {
                    public string Type => "upfront";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                        pipeline
                            .Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var alpha)
                            .Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var beta)
                            .HandleReplies(alpha, OnReply, OnGone)
                            .HandleReplies(beta, OnReply, OnGone)
                            .Finally(Done);

                {{StageMethods}}

                {{CarryOnExchange}}
                }
                """
            )
        );
        var once = ReadMigrated(first, path);
        Assert.Contains(
            Manual(first),
            todo => todo.Contains("ReasonTask.OnClosed uses its MailboxClosedReason", StringComparison.Ordinal)
        );
        Assert.Contains(
            Manual(first),
            todo =>
                todo.Contains("ReasonTask.OnAnswerToo is a reply handler and is also used at", StringComparison.Ordinal)
        );

        var again = await Run(first.Result);

        Assert.Empty(Changed(again));
        Assert.Equal(once, ReadMigrated(again, path));
        Assert.All(Manual(again), todo => Assert.Contains(todo, Manual(first)));
        Assert.NotEmpty(Manual(again));
    }

    [Fact]
    public async Task RunningAgain_ChangesAndReportsNothing()
    {
        const string servicePath = "App/logic/ServiceTask.cs";
        const string legacyPath = "App/logic/LegacyTask.cs";
        var app = AppWith(
                servicePath,
                $$"""
                public class MailboxTask : IServiceTask
                {
                    public string Type => "mailbox";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline)
                    {
                        PipelineBuilder builder = pipeline.Stage(Archive);
                        builder.Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out MailboxHandle reply);
                        return builder.ConcludeOnReplies(reply, OnAnswer, OnTimeout);
                    }

                    public ProcessTaskPipeline DefineEnd(PipelineBuilder pipeline) => pipeline.Stage(Revoke).Build();

                    public ProcessTaskPipeline DefineAbandon(PipelineBuilder pipeline) => pipeline.Build();

                    private Task<StageResult> Revoke(StageContext context) => Task.FromResult(StageResult.Completed());

                {{StageMethods}}

                {{ConcludingExchange}}
                }

                public sealed class ReplyEndpoint(IServiceTaskReplyForwarder forwarder)
                {
                    public Task Forward(Guid id) => forwarder.ForwardReply(mailboxId: id, "mailbox", "{}", "key");
                }
                """
            )
            .WithFile(
                legacyPath,
                Source(
                    $$"""
                    public class LegacyTask : IProcessTask
                    {
                        public string Type => "legacy";

                        public Task Start(string taskId, Instance instance) => Task.Delay(1);

                    {{PreviewStub}}
                    }
                    """
                )
            );

        var first = await Run(app);
        Assert.Empty(Manual(first));
        Assert.NotEmpty(Changed(first));
        var onceService = ReadMigrated(first, servicePath);
        var onceLegacy = ReadMigrated(first, legacyPath);
        Assert.Contains(
            "        PipelineBuilder.ServiceTask builder = pipeline.Stage(Archive);\n"
                + "        builder.ExternalStage(Send, OnAnswer, timeout: TimeSpan.FromDays(1), onTimeout: OnTimeout);\n"
                + "    }\n",
            onceService,
            StringComparison.Ordinal
        );

        var again = await Run(first.Result);

        Assert.Empty(again.Step(Id).Findings);
        Assert.Equal(onceService, ReadMigrated(again, servicePath));
        Assert.Equal(onceLegacy, ReadMigrated(again, legacyPath));

        // Without the stub, which stops the build.
        AssertCompilesAgainstCurrent(first, paths: [servicePath]);
    }

    [Fact]
    public async Task AppDeclaredPipelineBuilder_ReportsManualAndLeavesMethodsUnchanged()
    {
        const string path = "App/logic/OwnBuilder.cs";
        var original = """
            public class PipelineBuilder
            {
                public PipelineBuilder Build() => this;
            }

            public class OwnTask
            {
                public PipelineBuilder Configure(PipelineBuilder builder) => builder.Build();
            }
            """;

        var run = await Run(TestApp.Empty().WithFile(path, original));

        Assert.Equal(original, run.Text(path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.preview.appBuilder", finding.Code);
        Assert.Equal(FindingKind.Manual, finding.Kind);
    }

    [Fact]
    public async Task V8AppCompiledAgainstV8Sdk_MakesNoChangesAndReportsNothing()
    {
        const string path = "App/logic/Task.cs";
        var code = """
            using System.Threading.Tasks;
            using Altinn.App.Core.Internal.Process.ProcessTasks;
            using Altinn.Platform.Storage.Interface.Models;

            public class V8Task : IProcessTask
            {
                public string Type => "data";

                public Task Start(string taskId, Instance instance) => Task.CompletedTask;
            }
            """;
        var snapshot = UpgradeRun
            .Snapshot(TestApp.Empty().WithFile(path, code))
            .WithAnalysis(V8Code.Analysis, _v8Sdk.Value);

        var run = await Run(snapshot);

        Assert.Equal(code, run.Text(path));
        Assert.Empty(run.Step(Id).Findings);
        Assert.Empty(run.Step(Id).ChangedFiles);
    }

    [Fact]
    public async Task RewrittenDefineStart_PreventsProcessTaskLifecycleFromAddingDuplicateStub()
    {
        const string path = "App/logic/Task.cs";
        var run = await Run(
            AppWith(
                path,
                """
                public class HybridTask : IProcessTask
                {
                    public string Type => "hybrid";

                    public Task Start(string taskId, Instance instance) => Task.Delay(1);

                    public ProcessTaskPipeline DefineStart(PipelineBuilder pipeline) => pipeline.Stage(Begin).Build();

                    private Task<StageResult> Begin(StageContext context) => Task.FromResult(StageResult.Completed());
                }
                """
            ),
            new PreviewPipelines(),
            new ProcessTaskLifecycle()
        );

        Assert.Empty(Manual(run, Id));
        Assert.Empty(Manual(run, "csharp.processTaskLifecycle"));
        var warning = Assert.Single(run.Step("csharp.processTaskLifecycle").Findings);
        Assert.Equal("csharp.rewrite.lifecycle.keepMethod", warning.Code);
        Assert.Equal(FindingKind.Warning, warning.Kind);
        AssertCompilesAgainstCurrent(run);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PortStubWithoutProcessUsing_ImportsTheBuilderNamespaceOnlyWithTheProject(bool compiled)
    {
        const string path = "App/logic/QualifiedStubTask.cs";
        var code = """
            using System.Threading.Tasks;
            using Altinn.App.Core.Internal.Process.ProcessTasks;
            using Altinn.Platform.Storage.Interface.Models;

            public class QualifiedStubTask : IProcessTask
            {
                public string Type => "qualified";

                public Task Start(string taskId, Instance instance) => Task.Delay(1);

                public Altinn.App.Core.Features.Process.ProcessTaskPipeline DefineStart(
                    Altinn.App.Core.Features.Process.PipelineBuilder pipeline
                )
                {
                    #error Port Start to stages in DefineStart as the comment below says, then remove this line.
                }
            }
            """;
        var snapshot = UpgradeRun.Snapshot(TestApp.Empty().WithFile(path, code));
        if (compiled)
            snapshot = snapshot.WithAnalysis(V8Code.Analysis, _v8Sdk.Value);

        var run = await Run(snapshot, new PreviewPipelines(), new ProcessTaskLifecycle());

        Assert.Empty(Manual(run, Id));
        var migrated = ReadMigrated(run, path);
        Assert.StartsWith(
            compiled
                ? "using System.Threading.Tasks;\nusing Altinn.App.Core.Features.Process;\nusing Altinn.App.Core.Internal.Process.ProcessTasks;\n"
                : "using System.Threading.Tasks;\nusing Altinn.App.Core.Internal.Process.ProcessTasks;\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            $"public void DefineStart({(compiled ? "" : "Altinn.App.Core.Features.Process.")}PipelineBuilder.Lifecycle pipeline)",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "DefineStart still throws",
            Assert.Single(Manual(run, "csharp.processTaskLifecycle")),
            StringComparison.Ordinal
        );
        AssertCompilesAgainstCurrent(run, stubs: 1);
    }
}
