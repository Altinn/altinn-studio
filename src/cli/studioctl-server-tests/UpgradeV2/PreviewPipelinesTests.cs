using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Studioctl.Tests.UpgradeV2;

/// <summary>
/// Covers moving pipelines written for an earlier v9 preview to the current API. Each fixture runs without a
/// compilation, as the upgrade sees an app already on v9, and once migrated compiles against a stand-in of the current
/// API via <see cref="UpgradedApp.Compile"/>.
/// </summary>
public sealed partial class PreviewPipelinesTests
{
    private const string Id = "csharp.previewPipelines";

    private const string Usings = """
        using System;
        using System.Threading.Tasks;
        using Altinn.App.Core.Features.Process;
        using Altinn.App.Core.Internal.Process.ProcessTasks;
        using Altinn.Platform.Storage.Interface.Models;
        """;

    private const string CurrentApi = """
                public abstract record StageResult
                {
                    private protected StageResult() { }

                    public static StageResult Completed() => new CompletedStageResult();

                    public static StageResult Defer(TimeSpan delay, string? reason = null) => new CompletedStageResult();

                    public static StageResult FailedRetryable(string errorMessage) => new CompletedStageResult();

                    public static StageResult FailedPermanent(string errorMessage) => new CompletedStageResult();
                }

                public sealed record CompletedStageResult : StageResult
                {
                    internal CompletedStageResult() { }
                }

                public abstract record ServiceTaskReplyResult
                {
                    private protected ServiceTaskReplyResult() { }

                    public static ServiceTaskReplyResult AwaitNextReply() => new ServiceTaskAwaitNextReplyResult();

                    public static ServiceTaskReplyResult Completed() => ServiceTaskResult.Completed();

                    public static ServiceTaskReplyResult EndTask(string? action = null) => ServiceTaskResult.EndTask(action);

                    public static ServiceTaskReplyResult Defer(TimeSpan delay, string? reason = null) =>
                        ServiceTaskResult.Defer(delay, reason);

                    public static ServiceTaskReplyResult FailedRetryable(string errorMessage) =>
                        ServiceTaskResult.FailedRetryable(errorMessage);

                    public static ServiceTaskReplyResult FailedPermanent(string errorMessage) =>
                        ServiceTaskResult.FailedPermanent(errorMessage);
                }

                public sealed record ServiceTaskAwaitNextReplyResult : ServiceTaskReplyResult
                {
                    internal ServiceTaskAwaitNextReplyResult() { }
                }

                public abstract record ServiceTaskResult : ServiceTaskReplyResult
                {
                    private protected ServiceTaskResult() { }

                    public static new ServiceTaskResult Completed() => new CompletedServiceTaskResult();

                    public static new ServiceTaskResult EndTask(string? action = null) => new EndedServiceTaskResult(action);

                    public static new ServiceTaskResult Defer(TimeSpan delay, string? reason = null) =>
                        new DeferredServiceTaskResult(delay, reason);

                    public static new ServiceTaskResult FailedRetryable(string errorMessage) =>
                        new FailedServiceTaskResult(errorMessage);

                    public static new ServiceTaskResult FailedPermanent(string errorMessage) =>
                        new FailedServiceTaskResult(errorMessage);
                }

                public sealed record CompletedServiceTaskResult : ServiceTaskResult
                {
                    internal CompletedServiceTaskResult() { }
                }

                public sealed record EndedServiceTaskResult : ServiceTaskResult
                {
                    internal EndedServiceTaskResult(string? action) => Action = action;

                    public string? Action { get; }
                }

                public sealed record DeferredServiceTaskResult : ServiceTaskResult
                {
                    internal DeferredServiceTaskResult(TimeSpan delay, string? reason) => (Delay, Reason) = (delay, reason);

                    public TimeSpan Delay { get; }

                    public string? Reason { get; }
                }

                public sealed record FailedServiceTaskResult : ServiceTaskResult
                {
                    internal FailedServiceTaskResult(string errorMessage) => ErrorMessage = errorMessage;

                    public string ErrorMessage { get; }
                }

                public sealed record ReplyAddress
                {
                    public required Guid Id { get; init; }

                    public required DateTimeOffset Deadline { get; init; }
                }

                public abstract class PipelineBuilder
                {
                    private PipelineBuilder() { }

                    public sealed class Lifecycle : PipelineBuilder
                    {
                        public Lifecycle Stage(Func<StageContext, Task<StageResult>> work, ProcessStepOptions? options = null) =>
                            this;
                    }

                    public sealed class ServiceTask : PipelineBuilder
                    {
                        public ServiceTask Stage(
                            Func<StageContext, Task<ServiceTaskResult>> work,
                            ProcessStepOptions? options = null
                        ) => this;

                        public ServiceTask ExternalStage(
                            Func<StageContext, ReplyAddress, Task<ServiceTaskResult>> send,
                            Func<StageContext, ServiceTaskReply, Task<ServiceTaskReplyResult>> onReply,
                            TimeSpan? timeout = null,
                            Func<StageContext, Task<ServiceTaskResult>>? onTimeout = null,
                            ProcessStepOptions? options = null
                        ) => this;
                    }
                }

                public interface IServiceTask : IProcessTask
                {
                    void DefineExecute(PipelineBuilder.ServiceTask pipeline);
                }

                public enum ServiceTaskReplyForwardOutcome
                {
                    Unroutable = 0,
                    Late = 1,
                    PayloadTooLarge = 2,
                    TooManyReplies = 3,
                    Rejected = 4,
                    EngineUnavailable = 5,
                    SigningUnavailable = 6,
                }

                public sealed class ServiceTaskReplyForwardException(
                    ServiceTaskReplyForwardOutcome outcome,
                    Guid replyAddressId,
                    string? idempotencyKey,
                    string message,
                    Exception? innerException = null
                ) : Exception(message, innerException)
                {
                    public string? IdempotencyKey { get; } = idempotencyKey;

                    public bool IsTransient => false;

                    public ServiceTaskReplyForwardOutcome Outcome { get; } = outcome;

                    public Guid ReplyAddressId { get; } = replyAddressId;
                }

                public interface IServiceTaskReplyForwarder
                {
                    Task ForwardReply(
                        Guid replyAddressId,
                        string serviceTaskType,
                        string payload,
                        string idempotencyKey,
                        System.Threading.CancellationToken cancellationToken = default
                    );
                }

                public abstract record HandlerResult
                {
                    private protected HandlerResult() { }

                    public static HandlerResult Success() => new SuccessfulHandlerResult();

                    public static HandlerResult FailedPermanent(string errorMessage) => new FailedHandlerResult(errorMessage);
                }

                public sealed record SuccessfulHandlerResult : HandlerResult
                {
                    internal SuccessfulHandlerResult() { }
                }

                public sealed record FailedHandlerResult : HandlerResult
                {
                    internal FailedHandlerResult(string errorMessage) => ErrorMessage = errorMessage;

                    public string ErrorMessage { get; }
                }
        """;

    private const string SdkStub = $$"""
        #nullable enable
        using System;
        using System.Threading.Tasks;
        using Altinn.App.Core.Features.Process;
        using Altinn.App.Core.Internal.Process.ProcessTasks;

        namespace Altinn.Platform.Storage.Interface.Models
        {
            public class Instance { }
        }

        namespace Altinn.App.Core.Features.Process
        {
            public sealed class StageContext { }

            public sealed record ServiceTaskReply
            {
                public string Payload { get; init; } = "";
            }

            public sealed record ProcessStepOptions
            {
                public TimeSpan? WaitBudget { get; init; }
            }

        {{CurrentApi}}
        }

        namespace Altinn.App.Core.Internal.Process.ProcessTasks
        {
            public interface IProcessTask
            {
                string Type { get; }

                void DefineStart(PipelineBuilder.Lifecycle pipeline) { }
                void DefineEnd(PipelineBuilder.Lifecycle pipeline) { }
                void DefineAbandon(PipelineBuilder.Lifecycle pipeline) { }
            }
        }
        """;

    private static readonly Lazy<CSharpProject> _currentSdk = new(static () =>
        TestProject.Referencing(("Altinn.App.Core", SdkStub))
    );

    private static readonly Lazy<CSharpProject> _v8Sdk = new(static () =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                using System.Threading.Tasks;

                namespace Altinn.Platform.Storage.Interface.Models
                {
                    public class Instance { }
                }

                namespace Altinn.App.Core.Internal.Process.ProcessTasks
                {
                    using Altinn.Platform.Storage.Interface.Models;

                    public interface IProcessTask
                    {
                        string Type { get; }

                        Task Start(string taskId, Instance instance) => Task.CompletedTask;
                        Task End(string taskId, Instance instance) => Task.CompletedTask;
                        Task Abandon(string taskId, Instance instance) => Task.CompletedTask;
                    }
                }
                """
            )
        )
    );

    private const string StageMethods = """
            private Task<StageResult> Archive(StageContext context) => Task.FromResult(StageResult.Completed());

            private Task<ServiceTaskResult> Done(StageContext context) =>
                Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Defer(TimeSpan.FromMinutes(1)));
        """;

    private const string CarryOnExchange = """
            private Task<ServiceTaskOpeningStageResult> Send(StageContext context, ServiceTaskMailbox mailbox) =>
                Task.FromResult(ServiceTaskOpeningStageResult.Completed());

            private Task<StageExchangeResult> OnReply(StageContext context, ServiceTaskReply reply) =>
                Task.FromResult<StageExchangeResult>(StageExchangeResult.AwaitNextReply());

            private Task<StageResult> OnGone(StageContext context, MailboxClosedReason reason) =>
                Task.FromResult(StageResult.Completed());
        """;

    private const string ConcludingExchange = """
            private Task<ServiceTaskOpeningStageResult> Send(StageContext context, ServiceTaskMailbox mailbox) =>
                Task.FromResult(ServiceTaskOpeningStageResult.Completed());

            private Task<ServiceTaskExchangeResult> OnAnswer(StageContext context, ServiceTaskReply reply) =>
                Task.FromResult<ServiceTaskExchangeResult>(ServiceTaskResult.Success());

            private Task<ServiceTaskResult> OnTimeout(StageContext context, MailboxClosedReason reason) =>
                Task.FromResult<ServiceTaskResult>(ServiceTaskResult.FailedPermanent("No answer."));
        """;

    private const string PreviewStub = """
            public ProcessTaskPipeline DefineStart(PipelineBuilder pipeline)
            {
                #error Port Start to stages in DefineStart as the comment below says, then remove this line.
                // v9 no longer calls Start(string taskId, Instance instance). It runs the stages this method
                // composes when the task starts, inside the process transition and before it commits, and saves and
                // retries each stage on its own. Port the work in Start to stages here, then delete Start.
                // - Give each call to another service its own stage, so that a retry repeats only the stage that failed.
                //
                // return pipeline.Stage(FirstStage).Stage(SecondStage).Build();
            }
        """;

    private static string Source(string content) => (Usings + "\n" + content).ReplaceLineEndings("\n");

    private static TestApp AppWith(string path, string content) => TestApp.Empty().WithFile(path, Source(content));

    private static Task<UpgradeRun> Run(TestApp app, params IMigration[] migrations) =>
        UpgradeRun.Of(app, migrations.Length > 0 ? migrations : [new PreviewPipelines()]);

    private static Task<UpgradeRun> Run(AppSnapshot snapshot, params IMigration[] migrations) =>
        UpgradeRun.Of(snapshot, migrations.Length > 0 ? migrations : [new PreviewPipelines()]);

    private static IReadOnlyList<string> Changed(UpgradeRun run, string stepId = Id) =>
        [.. run.Step(stepId).Findings.Where(static f => f.Kind == FindingKind.Changed).Select(static f => f.Message)];

    private static IReadOnlyList<string> Manual(UpgradeRun run, string stepId = Id) =>
        [.. run.Step(stepId).Findings.Where(static f => f.Kind == FindingKind.Manual).Select(static f => f.Message)];

    private static IReadOnlyList<string> Warnings(UpgradeRun run, string stepId = Id) =>
        [.. run.Step(stepId).Findings.Where(static f => f.Kind == FindingKind.Warning).Select(static f => f.Message)];

    private static string ReadMigrated(UpgradeRun run, string path)
    {
        var text = run.Text(path);
        var diagnostics = CSharpSyntaxTree
            .ParseText(text, cancellationToken: TestContext.Current.CancellationToken)
            .GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static d => d.Severity == DiagnosticSeverity.Error && d.Id != "CS1029")
            .ToList();
        Assert.True(diagnostics.Count == 0, "Migrated file does not parse:\n" + string.Join("\n", diagnostics));
        return text;
    }

    private static IReadOnlyList<Diagnostic> CompileErrors(
        UpgradeRun run,
        IEnumerable<string>? paths = null,
        params string[] preprocessorSymbols
    )
    {
        var ct = TestContext.Current.CancellationToken;
        var options =
            preprocessorSymbols.Length > 0
                ? CSharpDocument.WithoutProject.WithPreprocessorSymbols(preprocessorSymbols)
                : CSharpDocument.WithoutProject;
        var selected =
            paths?.ToArray()
            ??
            [
                .. run
                    .Result.Paths.Select(static p => p.Value)
                    .Where(static p =>
                        p.StartsWith("App/", StringComparison.Ordinal) && p.EndsWith(".cs", StringComparison.Ordinal)
                    ),
            ];
        var compilation = UpgradedApp.Compile(
            _currentSdk.Value.WithoutCode,
            selected.Select(path => CSharpSyntaxTree.ParseText(run.Text(path), options, path, cancellationToken: ct))
        );
        return [.. compilation.GetDiagnostics(ct).Where(static d => d.Severity == DiagnosticSeverity.Error)];
    }

    private static void AssertCompilesAgainstCurrent(
        UpgradeRun run,
        int stubs = 0,
        IEnumerable<string>? paths = null,
        params string[] preprocessorSymbols
    )
    {
        var errors = CompileErrors(run, paths, preprocessorSymbols);
        Assert.True(
            errors.All(static error => error.Id == "CS1029") && errors.Count == stubs,
            $"Expected only the errors of {stubs} port stub(s) against the current API:\n" + string.Join("\n", errors)
        );
    }

    private static string[] Compositions(string text) =>
        [
            .. CSharpSyntaxTree
                .ParseText(text, cancellationToken: TestContext.Current.CancellationToken)
                .GetRoot(TestContext.Current.CancellationToken)
                .DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Where(static method => method.Identifier.ValueText == "DefineExecute")
                .Select(static method => method.ToFullString()),
        ];

    private static async Task<IReadOnlyList<string>> ReportedAndUnchanged(string fixture)
    {
        const string path = "App/logic/UnplacedTasks.cs";
        var original = Source(fixture);
        var run = await Run(TestApp.Empty().WithFile(path, original));

        Assert.Empty(Changed(run));
        Assert.Equal(original, run.Text(path));
        return Manual(run);
    }

    [Fact]
    public async Task ServiceTasks_TakeTheServiceTaskBuilder_AndReturnNothing()
    {
        const string path = "App/logic/ServiceTasks.cs";
        var run = await Run(
            AppWith(
                path,
                $$"""
                public class MailboxTask : IServiceTask
                {
                    public string Type => "mailbox";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                        pipeline
                            .Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out MailboxHandle handle)
                            .HandleReplies(handle, OnReply, OnGone)
                            .Stage(Archive)
                            .Finally(Done);

                {{StageMethods}}

                {{CarryOnExchange}}
                }

                public class OneStepTask : IServiceTask
                {
                    public string Type => "oneStep";

                    /// <summary>One step.</summary>
                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline)
                    {
                        return pipeline.Finally(Done);
                    }

                {{StageMethods}}
                }

                public class ConcludingTask : IServiceTask
                {
                    public string Type => "concluding";

                    ServiceTaskPipeline IServiceTask.DefineExecute(Altinn.App.Core.Features.Process.PipelineBuilder pipeline) =>
                        pipeline.Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out MailboxHandle handle).ConcludeOnReplies(handle, OnAnswer, OnTimeout);

                {{ConcludingExchange}}
                }
                """
            )
        );

        Assert.Empty(Manual(run));
        Assert.Empty(Warnings(run));
        Assert.Contains(
            Changed(run),
            ok =>
                ok.Contains(
                    "App/logic/ServiceTasks.cs:10: MailboxTask.DefineExecute takes a PipelineBuilder.ServiceTask and returns "
                        + "nothing, with Finally as Stage, with each send and its reply handler as one ExternalStage.",
                    StringComparison.Ordinal
                )
        );
        AssertCompilesAgainstCurrent(run);
        var migrated = ReadMigrated(run, path);
        Assert.Contains(
            "    public void DefineExecute(PipelineBuilder.ServiceTask pipeline) =>\n"
                + "        pipeline\n"
                + "            .ExternalStage(Send, OnReply, timeout: TimeSpan.FromDays(1), onTimeout: OnGone)\n"
                + "            .Stage(Archive)\n"
                + "            .Stage(Done);\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    /// <summary>One step.</summary>\n"
                + "    public void DefineExecute(PipelineBuilder.ServiceTask pipeline)\n"
                + "    {\n"
                + "        pipeline.Stage(Done);\n"
                + "    }\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    void IServiceTask.DefineExecute("
                + "Altinn.App.Core.Features.Process.PipelineBuilder.ServiceTask pipeline) =>\n"
                + "        pipeline.ExternalStage(Send, OnAnswer, timeout: TimeSpan.FromDays(1), onTimeout: OnTimeout);\n",
            migrated,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task LifecycleMethods_TakeTheLifecycleBuilder_AndReturnNothing()
    {
        const string path = "App/logic/LifecycleTasks.cs";
        var run = await Run(
            AppWith(
                path,
                """
                public class SigningTask : IProcessTask
                {
                    private readonly bool _skip = DateTime.Now.Year > 3000;

                    public string Type => "signing";

                    public ProcessTaskPipeline DefineEnd(PipelineBuilder pipeline) =>
                        pipeline.Stage(Revoke).Stage(Store).Build();

                    public ProcessTaskPipeline DefineStart(PipelineBuilder pipeline)
                    {
                        if (_skip)
                            return pipeline.Build();
                        pipeline.Stage(Revoke);
                        if (_skip)
                        {
                            return pipeline.Stage(Store).Build();
                        }

                        // Store last.
                        return pipeline
                            .Stage(Store)
                            .Build();

                        Task<StageResult> Store(StageContext context) => Task.FromResult(StageResult.Completed());
                    }

                    public ProcessTaskPipeline DefineAbandon(PipelineBuilder pipeline) => pipeline.Build();

                    private Task<StageResult> Revoke(StageContext context) => Task.FromResult(StageResult.Completed());

                    private Task<StageResult> Store(StageContext context) => Task.FromResult(StageResult.Completed());
                }

                public class IdleTask : IProcessTask
                {
                    public string Type => "idle";

                    public ProcessTaskPipeline DefineStart(PipelineBuilder pipeline)
                    {
                        // Nothing yet.
                        return pipeline.Build();
                    }
                }
                """
            )
        );

        Assert.Empty(Manual(run));
        Assert.Empty(Warnings(run));
        Assert.Equal(4, Changed(run).Count);
        AssertCompilesAgainstCurrent(run);
        var migrated = ReadMigrated(run, path);
        Assert.Contains(
            "    public void DefineEnd(PipelineBuilder.Lifecycle pipeline) =>\n"
                + "        pipeline.Stage(Revoke).Stage(Store);\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    public void DefineStart(PipelineBuilder.Lifecycle pipeline)\n"
                + "    {\n"
                + "        if (_skip)\n"
                + "            return;\n"
                + "        pipeline.Stage(Revoke);\n"
                + "        if (_skip)\n"
                + "        {\n"
                + "            pipeline.Stage(Store);\n"
                + "            return;\n"
                + "        }\n"
                + "\n"
                + "        // Store last.\n"
                + "        pipeline\n"
                + "            .Stage(Store);\n"
                + "\n"
                + "        Task<StageResult> Store(StageContext context) => Task.FromResult(StageResult.Completed());\n"
                + "    }\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    public void DefineAbandon(PipelineBuilder.Lifecycle pipeline) { }\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    public void DefineStart(PipelineBuilder.Lifecycle pipeline)\n"
                + "    {\n"
                + "        // Nothing yet.\n"
                + "    }\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("Build()", migrated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StatementCompositions_AndHelpers_TakeTheVariantTheyCompose()
    {
        const string path = "App/logic/StatementTask.cs";
        var run = await Run(
            AppWith(
                path,
                $$"""
                public class StatementTask : IServiceTask
                {
                    public string Type => "statement";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline)
                    {
                        PipelineBuilder builder = WithArchive(pipeline);
                        var next = builder.Stage(Archive);
                        PipelineBuilder? last = null;
                        last = next;
                        return last.Finally(Done);
                    }

                    public ProcessTaskPipeline DefineEnd(PipelineBuilder pipeline)
                    {
                        PipelineBuilder builder = pipeline;
                        return WithAudit(builder).Build();
                    }

                    private static PipelineBuilder WithArchive(PipelineBuilder pipeline) =>
                        pipeline.Stage(static context => Task.FromResult(StageResult.Completed()));

                    private PipelineBuilder WithAudit(PipelineBuilder pipeline) => pipeline.Stage(Audit);

                    private Task<StageResult> Audit(StageContext context) => Task.FromResult(StageResult.Completed());

                {{StageMethods}}
                }
                """
            )
        );

        Assert.Empty(Manual(run));
        Assert.Empty(Warnings(run));
        AssertCompilesAgainstCurrent(run);
        var migrated = ReadMigrated(run, path);
        Assert.Contains(
            "        PipelineBuilder.ServiceTask builder = WithArchive(pipeline);\n"
                + "        var next = builder.Stage(Archive);\n"
                + "        PipelineBuilder.ServiceTask? last = null;\n"
                + "        last = next;\n"
                + "        last.Stage(Done);\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "        PipelineBuilder.Lifecycle builder = pipeline;\n        WithAudit(builder);\n    }\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    private static PipelineBuilder.ServiceTask WithArchive(PipelineBuilder.ServiceTask pipeline) =>\n"
                + "        pipeline.Stage(static context => Task.FromResult(ServiceTaskResult.Completed()));\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    private PipelineBuilder.Lifecycle WithAudit(PipelineBuilder.Lifecycle pipeline) => pipeline.Stage(Audit);",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    private Task<StageResult> Audit(StageContext context) => Task.FromResult(StageResult.Completed());",
            migrated,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task FinallyOnAnotherReceiver_IsLeftAlone()
    {
        const string path = "App/logic/CleanupTask.cs";
        var run = await Run(
            AppWith(
                path,
                $$"""
                public sealed class Cleanup
                {
                    public Cleanup Finally(Func<StageContext, Task<ServiceTaskResult>> work) => this;

                    public Cleanup ConcludeOnReplies(int handle) => this;

                    public Cleanup HandleReplies(int handle) => this;

                    public Cleanup Stage(Func<StageContext, Task<StageResult>> work) => this;
                }

                public class CleanupTask : IServiceTask
                {
                    private readonly Cleanup _cleanup = new();

                    public string Type => "cleanup";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline)
                    {
                        _cleanup.Finally(Done);
                        var cleanup = new Cleanup().Stage(Archive);
                        cleanup.Finally(Done).ConcludeOnReplies(1).HandleReplies(2);
                        return pipeline.Finally(Done);
                    }

                    public void Run(Cleanup cleanup) => cleanup.Stage(Archive).Finally(Done);

                {{StageMethods}}
                }
                """
            )
        );

        Assert.Empty(Manual(run));
        Assert.Single(Changed(run));
        AssertCompilesAgainstCurrent(run);
        var migrated = ReadMigrated(run, path);
        Assert.Contains("        _cleanup.Finally(Done);\n", migrated, StringComparison.Ordinal);
        Assert.Contains(
            "        cleanup.Finally(Done).ConcludeOnReplies(1).HandleReplies(2);\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains("        pipeline.Stage(Done);\n", migrated, StringComparison.Ordinal);
        Assert.Contains(
            "    public void Run(Cleanup cleanup) => cleanup.Stage(Archive).Finally(Done);\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    private Task<StageResult> Archive(StageContext context)",
            migrated,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task HelperForBothKinds_AndAFieldOfTheBuilder_AreReported()
    {
        const string path = "App/logic/SharedTask.cs";
        var run = await Run(
            AppWith(
                path,
                $$"""
                public class SharedTask : IServiceTask
                {
                    private PipelineBuilder? _last;

                    public string Type => "shared";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) => WithArchive(pipeline).Finally(Done);

                    public ProcessTaskPipeline DefineStart(PipelineBuilder pipeline) => WithArchive(pipeline).Build();

                    private PipelineBuilder WithArchive(PipelineBuilder pipeline)
                    {
                        _last = pipeline;
                        return pipeline.Stage(Archive);
                    }

                {{StageMethods}}
                }
                """
            )
        );

        Assert.Empty(Warnings(run));
        Assert.Equal(2, Changed(run).Count);
        Assert.Collection(
            Manual(run),
            helper =>
            {
                Assert.StartsWith(
                    "App/logic/SharedTask.cs:16: SharedTask.WithArchive",
                    helper,
                    StringComparison.Ordinal
                );
                Assert.Contains(
                    "it composes both a service task and a lifecycle phase",
                    helper,
                    StringComparison.Ordinal
                );
            },
            field =>
            {
                Assert.StartsWith("App/logic/SharedTask.cs:8: this PipelineBuilder", field, StringComparison.Ordinal);
                Assert.Contains("cannot be given a variant", field, StringComparison.Ordinal);
            }
        );
        var migrated = ReadMigrated(run, path);
        Assert.Contains(
            "    public void DefineExecute(PipelineBuilder.ServiceTask pipeline) => WithArchive(pipeline).Stage(Done);\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    public void DefineStart(PipelineBuilder.Lifecycle pipeline) => WithArchive(pipeline);\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    private PipelineBuilder WithArchive(PipelineBuilder pipeline)\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains("    private PipelineBuilder? _last;\n", migrated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task PortStubFromAnEarlierUpgrade_BecomesTheCurrentStub(bool errorLineKept, bool compiled)
    {
        const string path = "App/logic/LegacyTask.cs";
        var stub = errorLineKept
            ? PreviewStub
            : string.Join(
                '\n',
                PreviewStub.Split('\n').Where(static line => !line.Contains("#error", StringComparison.Ordinal))
            );
        var app = AppWith(
            path,
            $$"""
            public class LegacyTask : IProcessTask
            {
                public string Type => "legacy";

                public Task Start(string taskId, Instance instance) => Task.Delay(1);

            {{stub}}
            }
            """
        );
        var snapshot = UpgradeRun.Snapshot(app);
        if (compiled)
            snapshot = snapshot.Given(V8Project.Value, _v8Sdk.Value);

        var run = await Run(snapshot, new PreviewPipelines(), new ProcessTaskLifecycle());

        Assert.Empty(Manual(run, Id));
        Assert.Contains(
            "still stops the build until Start is ported to stages",
            Assert.Single(Changed(run, Id)),
            StringComparison.Ordinal
        );
        // The updated stub still blocks the task. The lifecycle step reports the outstanding work exactly once.
        Assert.Contains(
            "DefineStart still throws",
            Assert.Single(Manual(run, "csharp.processTaskLifecycle")),
            StringComparison.Ordinal
        );
        Assert.Empty(Warnings(run, "csharp.processTaskLifecycle"));
        AssertCompilesAgainstCurrent(run, stubs: 1);
        var migrated = ReadMigrated(run, path);
        Assert.Single(migrated.Split("DefineStart(").Skip(1));
        Assert.Contains(
            "    public Task Start(string taskId, Instance instance) => Task.Delay(1);\n"
                + "\n"
                + "    public void DefineStart(PipelineBuilder.Lifecycle pipeline)\n"
                + "    {\n"
                + "        #error Port Start to stages in DefineStart as the comment below says, then remove this line.\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "        // pipeline.Stage(FirstStage).Stage(SecondStage);\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "        throw new NotImplementedException(\"Port Start to stages in DefineStart, then delete "
                + "the line that throws this exception.\");\n    }\n}",
            migrated,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("ProcessTaskPipeline", migrated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreprocessorDirectives_AroundTheRemovedBuild_AreKept()
    {
        const string path = "App/logic/DebugTask.cs";
        var run = await Run(
            AppWith(
                path,
                """
                public class DebugTask : IProcessTask
                {
                    public string Type => "debug";

                    public ProcessTaskPipeline DefineStart(PipelineBuilder pipeline)
                    {
                        pipeline.Stage(Revoke);
                #if DEBUG
                        pipeline.Stage(Trace);
                #endif
                        return pipeline.Build();
                    }

                    public ProcessTaskPipeline DefineEnd(PipelineBuilder pipeline) =>
                        pipeline
                            .Stage(Revoke)
                #if DEBUG
                            .Stage(Trace)
                #endif
                            .Build();

                    public ProcessTaskPipeline DefineAbandon(PipelineBuilder pipeline)
                    {
                        #region Stages
                        pipeline.Stage(Revoke);
                        #endregion
                        return pipeline.Build();
                    }

                    private Task<StageResult> Revoke(StageContext context) => Task.FromResult(StageResult.Completed());

                    private Task<StageResult> Trace(StageContext context) => Task.FromResult(StageResult.Completed());
                }
                """
            )
        );

        Assert.Empty(Manual(run));
        var migrated = run.Text(path);
        Assert.Contains("#if DEBUG\n        pipeline.Stage(Trace);\n#endif\n", migrated, StringComparison.Ordinal);
        Assert.Contains("#if DEBUG\n            .Stage(Trace)\n#endif\n", migrated, StringComparison.Ordinal);
        Assert.Contains("        #endregion\n", migrated, StringComparison.Ordinal);
        AssertCompilesAgainstCurrent(run);
        Assert.Empty(CompileErrors(run, preprocessorSymbols: "DEBUG"));
    }

    [Theory]
    [InlineData("public static class CommonStages", "static", "CommonStages.WithArchive(pipeline)")]
    [InlineData("public abstract class TaskBase", "protected", "base.WithArchive(pipeline)")]
    [InlineData("public static class PipelineExtensions", "static", "pipeline.WithArchive()")]
    public async Task BuilderFromAQualifiedHelperCall_EndsWithStage(string helperClass, string modifier, string call)
    {
        const string path = "App/logic/HelperTask.cs";
        var parameter = call.StartsWith("pipeline.", StringComparison.Ordinal) ? "this " : "";
        var run = await Run(
            AppWith(
                path,
                $$"""
                {{helperClass}}
                {
                    public {{modifier}} PipelineBuilder WithArchive({{parameter}}PipelineBuilder pipeline) =>
                        pipeline.Stage(static context => Task.FromResult(StageResult.Completed()));
                }

                public class HelperTask : {{(
                    helperClass.Contains("TaskBase", StringComparison.Ordinal) ? "TaskBase, " : ""
                )}}IServiceTask
                {
                    public string Type => "helper";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) => {{call}}.Finally(Done);

                {{StageMethods}}
                }
                """.Replace(
                    "public protected",
                    "protected",
                    StringComparison.Ordinal
                )
            )
        );

        Assert.Contains(
            Changed(run),
            ok => ok.Contains("HelperTask.DefineExecute takes a PipelineBuilder.ServiceTask", StringComparison.Ordinal)
        );
        var migrated = ReadMigrated(run, path);
        Assert.Contains($"=> {call}.Stage(Done);", migrated, StringComparison.Ordinal);
        Assert.Empty(Manual(run));
        AssertCompilesAgainstCurrent(run);
    }

    [Fact]
    public async Task BuilderAsATypeArgument_IsReported()
    {
        var run = await Run(
            AppWith(
                "App/logic/ConfigurableTask.cs",
                $$"""
                public class ConfigurableTask : IServiceTask
                {
                    private readonly Func<PipelineBuilder, PipelineBuilder> _configure = static pipeline => pipeline;

                    public string Type => "configurable";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) => _configure(pipeline).Finally(Done);

                {{StageMethods}}
                }
                """
            )
        );

        Assert.Contains(
            Manual(run),
            todo => todo.StartsWith("App/logic/ConfigurableTask.cs:8:", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task HelpersOfOneName_InDifferentTasks_TakeTheirOwnTasksVariant()
    {
        var run = await Run(
            AppWith(
                "App/logic/TwoTasks.cs",
                $$"""
                public class FirstTask : IServiceTask
                {
                    public string Type => "first";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) => Compose(pipeline).Finally(Done);

                    private PipelineBuilder Compose(PipelineBuilder pipeline) => pipeline.Stage(Archive);

                {{StageMethods}}
                }

                public class SecondTask : IProcessTask
                {
                    public string Type => "second";

                    public ProcessTaskPipeline DefineEnd(PipelineBuilder pipeline) => Compose(pipeline).Build();

                    private PipelineBuilder Compose(PipelineBuilder pipeline) => pipeline.Stage(Archive);

                {{StageMethods}}
                }
                """
            )
        );

        Assert.Empty(Manual(run));
        AssertCompilesAgainstCurrent(run);
    }

    [Fact]
    public async Task ThrowingPlaceholderStage_Compiles()
    {
        var run = await Run(
            AppWith(
                "App/logic/PlaceholderTask.cs",
                $$"""
                public class PlaceholderTask : IServiceTask
                {
                    public string Type => "placeholder";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                        pipeline.Stage(Archive).Finally(_ => throw new NotImplementedException());

                {{StageMethods}}
                }
                """
            )
        );

        Assert.Empty(Manual(run));
        AssertCompilesAgainstCurrent(run);
    }

    [Fact]
    public async Task DirectiveInAReturnOfTheBuilderAlone_IsReported_AndCommentsOfARemovedBuildStay()
    {
        const string path = "App/logic/DebugTask.cs";
        var run = await Run(
            AppWith(
                path,
                """
                public class DebugTask : IProcessTask
                {
                    public string Type => "debug";

                    public ProcessTaskPipeline DefineStart(PipelineBuilder pipeline)
                    {
                        return pipeline
                #if DEBUG
                            .Stage(Revoke)
                #endif
                            .Build();
                    }

                    public ProcessTaskPipeline DefineEnd(PipelineBuilder pipeline) =>
                        pipeline.Stage(Revoke) // Revoke last.
                            .Build();

                    public ProcessTaskPipeline DefineAbandon(PipelineBuilder pipeline) => pipeline /* nothing */.Build();

                    private Task<StageResult> Revoke(StageContext context) => Task.FromResult(StageResult.Completed());
                }
                """
            )
        );

        Assert.StartsWith(
            "App/logic/DebugTask.cs:10: DebugTask.DefineStart has preprocessor directives in the return at line 12",
            Assert.Single(Manual(run)),
            StringComparison.Ordinal
        );
        Assert.Equal(2, Changed(run).Count);
        var migrated = ReadMigrated(run, path);
        Assert.Contains(
            "        return pipeline\n#if DEBUG\n            .Stage(Revoke)\n#endif\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "        pipeline.Stage(Revoke) // Revoke last.\n            ;\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    public void DefineAbandon(PipelineBuilder.Lifecycle pipeline) { /* nothing */ }\n",
            migrated,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ExtensionHelper_OfALifecyclePhase_TakesTheLifecycleBuilder()
    {
        const string path = "App/logic/AuditTask.cs";
        var run = await Run(
            AppWith(
                path,
                """
                public static class AuditStages
                {
                    public static PipelineBuilder WithAudit(this PipelineBuilder pipeline) =>
                        pipeline.Stage(static context => Task.FromResult(StageResult.Completed()));
                }

                public class AuditTask : IProcessTask
                {
                    public string Type => "audit";

                    public ProcessTaskPipeline DefineEnd(PipelineBuilder pipeline) => pipeline.WithAudit().Build();
                }
                """
            )
        );

        Assert.Empty(Manual(run));
        Assert.Equal(2, Changed(run).Count);
        AssertCompilesAgainstCurrent(run);
        var migrated = ReadMigrated(run, path);
        Assert.Contains(
            "    public void DefineEnd(PipelineBuilder.Lifecycle pipeline) => pipeline.WithAudit();\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    public static PipelineBuilder.Lifecycle WithAudit(this PipelineBuilder.Lifecycle pipeline) =>\n",
            migrated,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task FinallyOnAReceiverTheUpgradeCannotFollow_IsReported_NotDone()
    {
        var todos = await ReportedAndUnchanged(
            $$"""
            public class StaticTask : IServiceTask
            {
                public string Type => "static";

                public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                    SharedStages.WithArchive(pipeline).Finally(Done);
            }

            public class BaseTask : LibraryTaskBase, IServiceTask
            {
                public string Type => "base";

                public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) => base.WithArchive(pipeline).Finally(Done);
            }

            public class ExtensionTask : IServiceTask
            {
                public string Type => "extension";

                public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) => pipeline.WithArchive().Finally(Done);
            }

            public class SavedTask : IServiceTask
            {
                private static PipelineBuilder? _saved;

                public string Type => "saved";

                public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) => _saved!.Finally(Done);
            }
            """
        );

        Assert.Collection(
            todos,
            todo =>
                Assert.Contains(
                    "StaticTask.DefineExecute has Finally at line 11 on something it cannot tell",
                    todo,
                    StringComparison.Ordinal
                ),
            todo =>
                Assert.Contains(
                    "BaseTask.DefineExecute has Finally at line 18 on something",
                    todo,
                    StringComparison.Ordinal
                ),
            todo =>
                Assert.Contains(
                    "ExtensionTask.DefineExecute has Finally at line 25 on something",
                    todo,
                    StringComparison.Ordinal
                ),
            todo =>
                Assert.Contains(
                    "SavedTask.DefineExecute has Finally at line 34 on something",
                    todo,
                    StringComparison.Ordinal
                ),
            todo =>
                Assert.Equal(
                    "App/logic/UnplacedTasks.cs:30: this PipelineBuilder is not a parameter or local of a method that composes a "
                        + "pipeline, so it cannot be given a variant. Use PipelineBuilder.ServiceTask for a service task's "
                        + "or PipelineBuilder.Lifecycle for DefineStart, DefineEnd and DefineAbandon.",
                    todo
                )
        );
    }

    [Fact]
    public async Task HelperOnAnInstance_IsNotFollowed_AndBothMethodsAreReported()
    {
        var run = await Run(
            AppWith(
                "App/logic/InstanceTask.cs",
                $$"""
                public class Stages
                {
                    public PipelineBuilder WithArchive(PipelineBuilder pipeline) =>
                        pipeline.Stage(static context => Task.FromResult(StageResult.Completed()));
                }

                public class InstanceTask : IServiceTask
                {
                    public string Type => "instance";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                        new Stages().WithArchive(pipeline).Finally(Done);

                {{StageMethods}}
                }
                """
            )
        );

        Assert.Empty(Changed(run));
        Assert.Collection(
            Manual(run),
            helper =>
                Assert.Contains(
                    "Stages.WithArchive takes or returns a PipelineBuilder, and nothing shows",
                    helper,
                    StringComparison.Ordinal
                ),
            execute =>
                Assert.Contains(
                    "InstanceTask.DefineExecute has Finally at line 17 on something",
                    execute,
                    StringComparison.Ordinal
                )
        );
    }

    [Fact]
    public async Task OldApiTheRulesCannotPlace_IsReported_NotDone()
    {
        var todos = await ReportedAndUnchanged(
            $$"""
            public class ConditionalTask : IServiceTask
            {
                public string Type => "conditional";

                public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) => pipeline?.Finally(Done)!;

            {{StageMethods}}
            }

            public class ConfiguredTask : IServiceTask
            {
                public string Type => "configured";

                public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline)
                {
                    Func<PipelineBuilder, PipelineBuilder> configure = static builder => builder;
                    return configure(pipeline).Stage(Archive).Finally(Done);
                }

            {{StageMethods}}
            }

            public class DebugTask : IServiceTask
            {
                public string Type => "debug";

                public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline)
                {
            #if DEBUG
                    return pipeline.Finally(Done);
            #else
                    return pipeline.Stage(Archive).Finally(Done);
            #endif
                }

            {{StageMethods}}
            }
            """
        );

        Assert.Collection(
            todos,
            todo =>
                Assert.Contains(
                    "ConditionalTask.DefineExecute has an expression body that is not a composed pipeline; Finally at line 10 on something",
                    todo,
                    StringComparison.Ordinal
                ),
            todo =>
                Assert.Contains(
                    "a PipelineBuilder it cannot give a variant at line 24; "
                        + "a PipelineBuilder it cannot give a variant at line 24, so",
                    Assert.Single(todo.Split("ConfiguredTask.DefineExecute has ").Skip(1)),
                    StringComparison.Ordinal
                ),
            todo =>
                Assert.Contains(
                    "DebugTask.DefineExecute has code disabled by a preprocessor directive at line 41 that names",
                    todo,
                    StringComparison.Ordinal
                )
        );
    }

    [Fact]
    public async Task DocReferences_ToTheRemovedApi_BecomeCodeSpans()
    {
        const string path = "App/logic/DocumentedTask.cs";
        var run = await Run(
            AppWith(
                path,
                """
                /// <summary>
                /// Ends with <see cref="PipelineBuilder.Finally"/> or <see cref="Altinn.App.Core.Features.Process.PipelineBuilder.ConcludeOnReplies">a concluding exchange</see>,
                /// after <see cref="PipelineBuilder.HandleReplies(MailboxHandle, Func{StageContext, ServiceTaskReply, Task{StageExchangeResult}}, Func{StageContext, MailboxClosedReason, Task{StageResult}}, ProcessStepOptions)"/>,
                /// waiting <see cref="MailboxOptions.Timeout"/> for a <see cref="ServiceTaskMailbox"/>.
                /// </summary>
                /// <seealso cref="PipelineBuilder"/>
                public class DocumentedTask : IProcessTask
                {
                    public string Type => "documented";

                    /// <summary>Returns <see cref="PipelineBuilder.Build"/> of <see cref="PipelineBuilder.Stage"/> calls.</summary>
                    public ProcessTaskPipeline DefineEnd(PipelineBuilder pipeline) => pipeline.Stage(Revoke).Build();

                    private Task<StageResult> Revoke(StageContext context) => Task.FromResult(StageResult.Completed());
                }
                """
            )
        );

        Assert.Empty(Manual(run));
        Assert.Contains(
            Changed(run),
            ok => ok.StartsWith("App/logic/DocumentedTask.cs: doc comments name", StringComparison.Ordinal)
        );
        var migrated = ReadMigrated(run, path);
        Assert.Contains(
            "/// Ends with <c>Stage</c> or <c>a concluding exchange</c>,\n/// after <c>ExternalStage</c>,\n"
                + "/// waiting <c>MailboxOptions.Timeout</c> for a <see cref=\"ReplyAddress\"/>.\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains("/// <seealso cref=\"PipelineBuilder\"/>\n", migrated, StringComparison.Ordinal);
        Assert.Contains(
            "    /// <summary>Returns <c>Build</c> of <c>Stage</c> calls.</summary>\n"
                + "    public void DefineEnd(PipelineBuilder.Lifecycle pipeline) => pipeline.Stage(Revoke);\n",
            migrated,
            StringComparison.Ordinal
        );
        // With doc comments checked, no reference is left that the current API cannot resolve, or only ambiguously.
        var ct = TestContext.Current.CancellationToken;
        var diagnosed = UpgradedApp.Compile(
            _currentSdk.Value.WithoutCode,
            [
                CSharpSyntaxTree.ParseText(
                    migrated,
                    CSharpDocument.WithoutProject.WithDocumentationMode(DocumentationMode.Diagnose),
                    path,
                    cancellationToken: ct
                ),
            ]
        );
        Assert.DoesNotContain(diagnosed.GetDiagnostics(ct), static d => d.Id is "CS1574" or "CS0419" or "CS1580");
        var second = await Run(run.Result);
        Assert.Empty(second.Step(Id).Findings);
    }

    [Fact]
    public async Task TriviaInAndAfterARemovedBuild_Stays()
    {
        const string path = "App/logic/QuietTask.cs";
        var run = await Run(
            AppWith(
                path,
                """
                public class QuietTask : IProcessTask
                {
                    public string Type => "quiet";

                    public ProcessTaskPipeline DefineStart(PipelineBuilder pipeline)
                    {
                        return pipeline /* nothing */ .Build(); // Nothing yet.
                    }

                    public ProcessTaskPipeline DefineEnd(PipelineBuilder pipeline)
                    {
                        return pipeline
                            .Stage(Revoke)
                #if DEBUG
                            .Stage(Revoke)
                #endif
                            .Build();
                    }

                    public ProcessTaskPipeline DefineAbandon(PipelineBuilder pipeline) =>
                        pipeline
                #if DEBUG
                            .Stage(Revoke)
                #endif
                            .Build();

                    private Task<StageResult> Revoke(StageContext context) => Task.FromResult(StageResult.Completed());
                }
                """
            )
        );

        Assert.Contains(
            "QuietTask.DefineAbandon has preprocessor directives in an expression body that is only Build()",
            Assert.Single(Manual(run)),
            StringComparison.Ordinal
        );
        Assert.Equal(2, Changed(run).Count);
        var migrated = ReadMigrated(run, path);
        Assert.Contains("    {\n          /* nothing */  // Nothing yet.\n    }\n", migrated, StringComparison.Ordinal);
        Assert.Contains(
            "        pipeline\n            .Stage(Revoke)\n#if DEBUG\n            .Stage(Revoke)\n#endif\n            ;\n    }\n",
            migrated,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task FinallyAsAMethodGroup_IsReported()
    {
        var run = await Run(
            AppWith(
                "App/logic/GroupTask.cs",
                $$"""
                public class GroupTask : IServiceTask
                {
                    public string Type => "group";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline)
                    {
                        Func<Func<StageContext, Task<ServiceTaskResult>>, ProcessStepOptions?, ServiceTaskPipeline> end =
                            pipeline.Stage(Archive).Finally;
                        return end(Done, null);
                    }

                {{StageMethods}}
                }
                """
            )
        );

        Assert.Empty(Changed(run));
        Assert.Contains("Finally at line 13 as a method group", Assert.Single(Manual(run)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("namespace MyApp\n{\nusing static MyApp.Stages.CommonStages;\n", "}\n")]
    [InlineData("namespace MyApp;\n\nusing static MyApp.Stages.CommonStages;\n", "")]
    public async Task HelperThroughAUsingStaticInANamespace_EndsWithStage(string opening, string closing)
    {
        const string path = "App/logic/StaticTask.cs";
        var app = AppWith(
                "App/logic/Stages.cs",
                """
                namespace MyApp.Stages
                {
                    public static class CommonStages
                    {
                        public static PipelineBuilder WithArchive(PipelineBuilder pipeline) =>
                            pipeline.Stage(static context => Task.FromResult(StageResult.Completed()));
                    }
                }
                """
            )
            .WithFile(
                path,
                Source(
                    opening
                        + $$"""
                        public class StaticTask : IServiceTask
                        {
                            public string Type => "static";

                            public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) => WithArchive(pipeline).Finally(Done);

                        {{StageMethods}}
                        }

                        """
                        + closing
                )
            );

        var run = await Run(app);

        Assert.Empty(Manual(run));
        Assert.Contains("=> WithArchive(pipeline).Stage(Done);", ReadMigrated(run, path), StringComparison.Ordinal);
        AssertCompilesAgainstCurrent(run);
    }

    [Theory]
    [InlineData("containing type")]
    [InlineData("base class")]
    [InlineData("using static")]
    [InlineData("global using static")]
    public async Task BareHelperCall_IsFoundWhereCSharpLooks_AndEndsWithStage(string where)
    {
        const string path = "App/logic/BareTask.cs";
        const string helper = """
                public static PipelineBuilder WithArchive(PipelineBuilder pipeline) =>
                    pipeline.Stage(static context => Task.FromResult(StageResult.Completed()));
            """;
        var bareTask = $$"""
            public class BareTask : {{(where == "base class" ? "TaskBase, " : "")}}IServiceTask
            {
                public string Type => "bare";

                public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) => WithArchive(pipeline).Finally(Done);

            {{StageMethods}}
            }
            """;
        var body = where switch
        {
            "containing type" => $"public class Outer\n{{\n{helper}\n\n{bareTask}\n}}\n",
            "base class" => $"public abstract class TaskBase\n{{\n{helper}\n}}\n\n{bareTask}",
            "using static" => $"using static MyApp.Stages.CommonStages;\n\n{bareTask}",
            _ => bareTask,
        };
        var app = AppWith(path, body);
        if (where.EndsWith("using static", StringComparison.Ordinal))
        {
            app = app.WithFile(
                "App/logic/Stages.cs",
                Source($"namespace MyApp.Stages\n{{\npublic static class CommonStages\n{{\n{helper}\n}}\n}}\n")
            );
        }

        if (where == "global using static")
            app = app.WithFile("App/logic/GlobalUsings.cs", "global using static MyApp.Stages.CommonStages;\n");

        var run = await Run(app);

        Assert.Empty(Manual(run));
        Assert.Contains("=> WithArchive(pipeline).Stage(Done);", ReadMigrated(run, path), StringComparison.Ordinal);
        AssertCompilesAgainstCurrent(run);
    }

    [Fact]
    public async Task CallOnALocalNamedLikeAType_DoesNotReachThatTypesHelper()
    {
        const string path = "App/logic/AuditedTask.cs";
        var run = await Run(
            AppWith(
                path,
                $$"""
                public static class Audit
                {
                    public static PipelineBuilder Log(PipelineBuilder pipeline) =>
                        pipeline.Stage(static context => Task.FromResult(StageResult.Completed()));
                }

                public sealed class Recorder
                {
                    public void Log(object value) { }
                }

                public class AuditedTask : IServiceTask
                {
                    public string Type => "audited";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline)
                    {
                        var Audit = new Recorder();
                        Audit.Log(pipeline);
                        return pipeline.Finally(Done);
                    }

                    public ProcessTaskPipeline DefineEnd(PipelineBuilder pipeline) => Audit.Log(pipeline).Build();

                {{StageMethods}}
                }
                """
            )
        );

        Assert.Empty(Manual(run));
        Assert.Contains(
            "    public static PipelineBuilder.Lifecycle Log(PipelineBuilder.Lifecycle pipeline) =>\n",
            ReadMigrated(run, path),
            StringComparison.Ordinal
        );
        AssertCompilesAgainstCurrent(run);
    }

    [Theory]
    [InlineData("nameof(pipeline.ConcludeOnReplies)")]
    [InlineData("nameof(PipelineBuilder.Build)")]
    [InlineData("nameof(Report.Build)")]
    public async Task MethodGroupOfTheBuilder_IsReported_NotDone_AndOfAnotherType_IsLeftAlone(string named)
    {
        const string path = "App/logic/NamingTask.cs";
        var original = Source(
            $$"""
            public sealed class Report
            {
                public string Build() => "";
            }

            public class NamingTask : IServiceTask
            {
                public string Type => "naming";

                public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline)
                {
                    Console.WriteLine({{named}});
                    return pipeline.Finally(Done);
                }

            {{StageMethods}}
            }
            """
        );

        var run = await Run(TestApp.Empty().WithFile(path, original));

        if (named.Contains("Report", StringComparison.Ordinal))
        {
            Assert.Empty(Manual(run));
            Assert.Contains("        pipeline.Stage(Done);\n", ReadMigrated(run, path), StringComparison.Ordinal);
            AssertCompilesAgainstCurrent(run);
        }
        else
        {
            Assert.Empty(Changed(run));
            Assert.Contains(
                $"NamingTask.DefineExecute has {named.Split('.')[^1].TrimEnd(')')} at line 17 as a method group",
                Assert.Single(Manual(run)),
                StringComparison.Ordinal
            );
            Assert.Equal(original, run.Text(path));
        }
    }

    [Fact]
    public async Task FinallyOnACallHoldingAHelperCall_IsReported_NotDone()
    {
        var todos = await ReportedAndUnchanged(
            $$"""
            public class WrappedTask : IServiceTask
            {
                public string Type => "wrapped";

                public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) => Wrap(Prepared()).Finally(Done);

                private static PipelineBuilder Prepared() => new();

                private static T Wrap<T>(T value) => value;

            {{StageMethods}}
            }
            """
        );

        Assert.Collection(
            todos,
            todo =>
                Assert.Contains(
                    "WrappedTask.DefineExecute has Finally at line 10 on something it cannot tell",
                    todo,
                    StringComparison.Ordinal
                ),
            todo =>
                Assert.Contains(
                    "WrappedTask.Prepared takes or returns a PipelineBuilder, and nothing shows",
                    todo,
                    StringComparison.Ordinal
                )
        );
    }

    [Fact]
    public async Task MailboxPairInOneChain_BecomesOneExternalStage_LaidOutAsTheSendWas()
    {
        const string path = "App/logic/ArchiveTask.cs";
        var run = await Run(
            AppWith(
                path,
                $$"""
                public class ArchiveTask : IServiceTask
                {
                    public string Type => "archive";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                        pipeline
                            .Stage(Archive)
                            .Stage(
                                Send,
                                // Long enough for the archive.
                                new MailboxOptions { Timeout = TimeSpan.FromMinutes(20) },
                                out MailboxHandle archive
                            )
                            .HandleReplies(archive, onMessage: OnReply, onClosed: OnGone)
                            .Finally(Done);

                {{StageMethods}}

                {{CarryOnExchange}}
                }
                """
            )
        );

        Assert.Empty(Manual(run));
        AssertCompilesAgainstCurrent(run);
        Assert.Contains(
            "    public void DefineExecute(PipelineBuilder.ServiceTask pipeline) =>\n"
                + "        pipeline\n"
                + "            .Stage(Archive)\n"
                + "            .ExternalStage(\n"
                + "                Send,\n"
                + "                OnReply,\n"
                + "                // Long enough for the archive.\n"
                + "                timeout: TimeSpan.FromMinutes(20),\n"
                + "                onTimeout: OnGone\n"
                + "            )\n"
                + "            .Stage(Done);\n",
            ReadMigrated(run, path),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task MailboxPairAcrossTwoStatements_BecomesOneExternalStage_WhereTheSendWas()
    {
        const string path = "App/logic/SplitTasks.cs";
        var run = await Run(
            AppWith(
                path,
                $$"""
                public class SplitTask : IServiceTask
                {
                    public string Type => "split";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline)
                    {
                        pipeline.Stage(Archive);
                        // Send to the archive.
                        pipeline.Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var archive);
                        pipeline.HandleReplies(archive, OnReply, OnGone);
                        return pipeline.Finally(Done);
                    }

                {{StageMethods}}

                {{CarryOnExchange}}
                }

                public class DeclaredTask : IServiceTask
                {
                    public string Type => "declared";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline)
                    {
                        var sent = pipeline.Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out MailboxHandle answer);
                        return sent.ConcludeOnReplies(answer, OnAnswer, OnTimeout);
                    }

                {{ConcludingExchange}}
                }
                """
            )
        );

        Assert.Empty(Manual(run));
        AssertCompilesAgainstCurrent(run);
        var migrated = ReadMigrated(run, path);
        Assert.Contains(
            "    public void DefineExecute(PipelineBuilder.ServiceTask pipeline)\n"
                + "    {\n"
                + "        pipeline.Stage(Archive);\n"
                + "        // Send to the archive.\n"
                + "        pipeline.ExternalStage(Send, OnReply, timeout: TimeSpan.FromDays(1), onTimeout: OnGone);\n"
                + "        pipeline.Stage(Done);\n"
                + "    }\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    public void DefineExecute(PipelineBuilder.ServiceTask pipeline)\n"
                + "    {\n"
                + "        var sent = pipeline.ExternalStage(Send, OnAnswer, timeout: TimeSpan.FromDays(1), "
                + "onTimeout: OnTimeout);\n"
                + "    }\n",
            migrated,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task Timeout_ComesFromMailboxOptionsWrittenInTheSend_AndAHeldValueIsReported()
    {
        const string path = "App/logic/TimeoutTasks.cs";
        var run = await Run(
            AppWith(
                path,
                $$"""
                public class TargetTypedTask : IServiceTask
                {
                    public string Type => "targetTyped";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                        pipeline.Stage(Send, new() { Timeout = TimeSpan.FromHours(6) }, out var handle).ConcludeOnReplies(handle, OnAnswer, OnTimeout);

                {{ConcludingExchange}}
                }

                public class HeldTask : IServiceTask
                {
                    private static readonly MailboxOptions _mailbox = new() { Timeout = TimeSpan.FromDays(1) };

                    public string Type => "held";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                        pipeline.Stage(Send, _mailbox, out var handle).ConcludeOnReplies(handle, OnAnswer, OnTimeout);

                {{ConcludingExchange}}
                }
                """
            )
        );

        Assert.Contains(
            "        pipeline.ExternalStage(Send, OnAnswer, timeout: TimeSpan.FromHours(6), onTimeout: OnTimeout);\n",
            ReadMigrated(run, path),
            StringComparison.Ordinal
        );
        Assert.Contains(
            Manual(run),
            todo =>
                todo.StartsWith(
                    "App/logic/TimeoutTasks.cs:29: HeldTask.DefineExecute has the MailboxOptions of "
                        + "the send at line 30, whose timeout is not written in the call as new MailboxOptions { Timeout = ... }",
                    StringComparison.Ordinal
                )
        );
        Assert.Contains(
            "App/logic/TimeoutTasks.cs:25: MailboxOptions was removed. Give ExternalStage the timeout as timeout:.",
            Manual(run)
        );
    }

    [Fact]
    public async Task OnClosed_ThatIgnoresItsReason_BecomesOnTimeout_AsAMethodGroupOrALambda()
    {
        const string path = "App/logic/TimeoutTasks.cs";
        var run = await Run(
            AppWith(
                path,
                $$"""
                public class LambdaTask : IServiceTask
                {
                    public string Type => "lambda";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                        pipeline
                            .Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var first)
                            .HandleReplies(first, OnReply, (context, reason) => Task.FromResult(StageResult.Completed()))
                            .Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var second)
                            .HandleReplies(second, OnReply, static async (_, _) => StageResult.FailedPermanent("No reply."))
                            .Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var fourth)
                            .HandleReplies(fourth, OnReply, OnGone)
                            .Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var third)
                            .ConcludeOnReplies(third, OnAnswer, delegate (StageContext context, MailboxClosedReason reason) { return Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success()); });

                    private Task<ServiceTaskExchangeResult> OnAnswer(StageContext context, ServiceTaskReply reply) =>
                        Task.FromResult<ServiceTaskExchangeResult>(ServiceTaskResult.Success());

                {{CarryOnExchange}}
                }
                """
            )
        );

        Assert.Empty(Manual(run));
        AssertCompilesAgainstCurrent(run);
        var migrated = ReadMigrated(run, path);
        Assert.Contains(
            "            .ExternalStage(Send, OnReply, timeout: TimeSpan.FromDays(1), onTimeout: context => "
                + "Task.FromResult(ServiceTaskResult.Completed()))\n"
                + "            .ExternalStage(Send, OnReply, timeout: TimeSpan.FromDays(1), onTimeout: static async _ => "
                + "ServiceTaskResult.FailedPermanent(\"No reply.\"))\n"
                + "            .ExternalStage(Send, OnReply, timeout: TimeSpan.FromDays(1), onTimeout: OnGone)\n"
                + "            .ExternalStage(Send, OnAnswer, timeout: TimeSpan.FromDays(1), onTimeout: delegate "
                + "(StageContext context) { return Task.FromResult<ServiceTaskResult>(ServiceTaskResult.EndTask()); });\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    private Task<ServiceTaskResult> OnGone(StageContext context) =>\n"
                + "        Task.FromResult(ServiceTaskResult.Completed());\n",
            migrated,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task OnClosed_ThatUsesItsReason_IsReported_AsTheMethodOrTheComposition()
    {
        const string path = "App/logic/ReasonTasks.cs";
        var run = await Run(
            AppWith(
                path,
                $$"""
                public class MethodTask : IServiceTask
                {
                    public string Type => "method";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                        pipeline.Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var handle).ConcludeOnReplies(handle, OnAnswer, OnClosed);

                    private Task<ServiceTaskResult> OnClosed(StageContext context, MailboxClosedReason reason) =>
                        Task.FromResult<ServiceTaskResult>(ServiceTaskResult.FailedPermanent($"Closed: {reason}."));

                    private Task<ServiceTaskOpeningStageResult> Send(StageContext context, ServiceTaskMailbox mailbox) =>
                        Task.FromResult(ServiceTaskOpeningStageResult.Completed());

                    private Task<ServiceTaskExchangeResult> OnAnswer(StageContext context, ServiceTaskReply reply) =>
                        Task.FromResult<ServiceTaskExchangeResult>(ServiceTaskResult.Success());
                }

                public class LambdaTask : IServiceTask
                {
                    public string Type => "lambda";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                        pipeline
                            .Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var handle)
                            .HandleReplies(handle, OnReply, (context, reason) => Task.FromResult(StageResult.FailedPermanent($"{reason}")))
                            .Finally(Done);

                {{StageMethods}}

                {{CarryOnExchange}}
                }
                """
            )
        );

        var migrated = ReadMigrated(run, path);
        Assert.Contains(
            "        pipeline.ExternalStage(Send, OnAnswer, timeout: TimeSpan.FromDays(1), onTimeout: OnClosed);\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "App/logic/ReasonTasks.cs:13: MethodTask.OnClosed uses its MailboxClosedReason, which "
                + "onTimeout is not given, so its result type and parameters were not rewritten. Make it a method that returns "
                + "Task<ServiceTaskResult> and takes only the StageContext: onTimeout runs when the timeout passes.",
            Manual(run)
        );
        Assert.Contains(
            "    private Task<ServiceTaskResult> OnClosed(StageContext context, MailboxClosedReason reason) =>\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            Manual(run),
            todo =>
                todo.StartsWith(
                    "App/logic/ReasonTasks.cs:27: LambdaTask.DefineExecute has an "
                        + "onClosed at line 30 that uses its MailboxClosedReason",
                    StringComparison.Ordinal
                )
        );
        Assert.Contains(
            "            .HandleReplies(handle, OnReply, (context, reason) => "
                + "Task.FromResult(StageResult.FailedPermanent($\"{reason}\")))\n",
            migrated,
            StringComparison.Ordinal
        );
        Assert.Contains(
            Manual(run),
            todo => todo.Contains(":13: MailboxClosedReason was removed", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(Manual(run), todo => todo.Contains(":30: MailboxClosedReason", StringComparison.Ordinal));

        var repeated = await Run(run.Result);
        Assert.Equal(migrated, ReadMigrated(repeated, path));
        static Finding TimeoutAction(UpgradeRun r) =>
            Assert.Single(
                r.Step(Id).Findings,
                static finding => finding.Code == "csharp.rewrite.preview.step.usesReason"
            );
        var firstAction = TimeoutAction(run);
        var action = TimeoutAction(repeated);
        Assert.Equal(FindingKind.Manual, action.Kind);
        Assert.Equal(firstAction.Message, action.Message);
        Assert.Equal(new Evidence(AppPath.Parse(path), 13, "MethodTask.OnClosed"), Assert.Single(action.Evidence));
        Assert.Contains(
            Manual(repeated),
            todo => todo.Contains("MethodTask.OnClosed uses its MailboxClosedReason", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task CurrentTimeouts_OnlyReportAnUnresolvedHandlerOnce()
    {
        const string path = "App/logic/Timeouts.cs";
        var original = Source(
            """
            public class TaskWithTimeouts : IServiceTask
            {
                public void DefineExecute(PipelineBuilder.ServiceTask pipeline)
                {
                    pipeline.Stage(Begin).ExternalStage(Send, Reply, timeout: TimeSpan.Zero, onTimeout: Pending);
                    pipeline.Stage(Begin).ExternalStage(Send, Reply, timeout: TimeSpan.Zero, onTimeout: this.Pending);
                    pipeline.ExternalStage(Send, Reply, timeout: TimeSpan.Zero, onTimeout: Ready);
                    other.ExternalStage(Send, Reply, timeout: TimeSpan.Zero, onTimeout: Unrelated);
                }

                private Task<StageResult> Pending(StageContext context, MailboxClosedReason reason) => Close(reason);
                private Task<ServiceTaskResult> Ready(StageContext context) => Close();
                private Task<ServiceTaskResult> Unrelated(StageContext context, MailboxClosedReason reason) => Close(reason);
                private Task<ServiceTaskResult> Unused(StageContext context, MailboxClosedReason reason) => Close(reason);
            }
            """
        );

        var run = await Run(TestApp.Empty().WithFile(path, original));

        var action = Assert.Single(
            run.Step(Id).Findings,
            static finding => finding.Code == "csharp.rewrite.preview.step.usesReason"
        );
        Assert.Equal("TaskWithTimeouts.Pending", Assert.Single(action.Evidence).Symbol);
        Assert.Equal(original, ReadMigrated(run, path));
    }

    [Fact]
    public async Task Options_GivenOnceOrAlike_AreKept_AndOptionsThatDiffer_AreReported()
    {
        const string path = "App/logic/OptionsTasks.cs";
        const string options = """
                private static readonly ProcessStepOptions Patient = new() { WaitBudget = TimeSpan.FromMinutes(5) };

                private static readonly ProcessStepOptions Hasty = new() { WaitBudget = TimeSpan.FromSeconds(5) };
            """;
        var run = await Run(
            AppWith(
                path,
                $$"""
                public class OptionsTask : IServiceTask
                {
                    public string Type => "options";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                        pipeline
                            .Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var first, Patient)
                            .HandleReplies(first, OnReply, OnGone)
                            .Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var second)
                            .HandleReplies(second, OnReply, OnGone, options: Patient)
                            .Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var third, options: Patient)
                            .HandleReplies(third, OnReply, OnGone, Patient)
                            .Finally(Done);

                {{options}}

                {{StageMethods}}

                {{CarryOnExchange}}
                }

                public class DifferingTask : IServiceTask
                {
                    public string Type => "differing";

                    public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                        pipeline
                            .Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var handle, Patient)
                            .HandleReplies(handle, OnReply, OnGone, Hasty)
                            .Finally(Done);

                {{options}}

                {{StageMethods}}

                {{CarryOnExchange}}
                }
                """
            )
        );

        var migrated = ReadMigrated(run, path);
        Assert.Contains(
            "            .ExternalStage(Send, OnReply, timeout: TimeSpan.FromDays(1), onTimeout: OnGone, options: Patient)\n"
                + "            .ExternalStage(Send, OnReply, timeout: TimeSpan.FromDays(1), onTimeout: OnGone, options: Patient)\n"
                + "            .ExternalStage(Send, OnReply, timeout: TimeSpan.FromDays(1), onTimeout: OnGone, options: Patient)\n"
                + "            .Stage(Done);\n",
            migrated,
            StringComparison.Ordinal
        );
        var lines = migrated.Split('\n');
        int LineOf(string text) => Array.FindIndex(lines, line => line.Contains(text, StringComparison.Ordinal)) + 1;
        var (method, send, reply) = (
            LineOf("public class DifferingTask") + 4,
            LineOf("out var handle, Patient)"),
            LineOf("OnGone, Hasty)")
        );
        Assert.Equal((40, 42, 43), (method, send, reply));
        var action = Assert.Single(
            run.Step(Id).Findings,
            static finding => finding.Code == "csharp.rewrite.preview.blockedComposition"
        );
        Assert.Equal(FindingKind.Manual, action.Kind);
        Assert.Contains($":{method}:", action.Message, StringComparison.Ordinal);
        Assert.Contains($"{send} and {reply}", action.Message, StringComparison.Ordinal);
        Assert.Contains(
            run.Step(Id).Findings,
            static finding => finding.Kind == FindingKind.Manual && finding.Code == "csharp.rewrite.preview.references"
        );
        var appPath = AppPath.Parse(path);
        Assert.Equal(
            [
                new Evidence(appPath, 43, "DifferingTask.DefineExecute"),
                new Evidence(appPath, 45, "Stage"),
                new Evidence(appPath, 46, ""),
            ],
            action.Evidence
        );
    }

    [Fact]
    public async Task HandlerThatDoesNotDirectlyFollowItsSend_IsReported_NotDone()
    {
        const string path = "App/logic/OrderTasks.cs";
        var original = Source(
            $$"""
            public class BetweenTask : IServiceTask
            {
                public string Type => "between";

                public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                    pipeline
                        .Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var handle)
                        .Stage(Archive)
                        .HandleReplies(handle, OnReply, OnGone)
                        .Finally(Done);

            {{StageMethods}}

            {{CarryOnExchange}}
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

            public class SplitTask : IServiceTask
            {
                public string Type => "split";

                public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline)
                {
                    pipeline.Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var handle);
                    pipeline.Stage(Archive);
                    return pipeline.HandleReplies(handle, OnReply, OnGone).Finally(Done);
                }

            {{StageMethods}}

            {{CarryOnExchange}}
            }
            """
        );

        var run = await Run(TestApp.Empty().WithFile(path, original));

        var todos = Manual(run).Where(static todo => todo.Contains(".DefineExecute has", StringComparison.Ordinal));
        var migrated = ReadMigrated(run, path);
        Assert.Collection(
            todos,
            between =>
                Assert.Contains(
                    "BetweenTask.DefineExecute has HandleReplies at line 14, not directly after its send at line 12, "
                        + "where one ExternalStage would change when the send goes out, so it was left as it is. Make it "
                        + "take a PipelineBuilder.ServiceTask",
                    between,
                    StringComparison.Ordinal
                ),
            upfront =>
                Assert.Contains(
                    "HandleReplies at line 40, not directly after its send at line 38, where one ExternalStage would "
                        + "change when the send goes out; HandleReplies at line 41, not directly after its send at line 39",
                    upfront,
                    StringComparison.Ordinal
                ),
            split =>
                Assert.Contains(
                    "HandleReplies at line 67, not directly after its send at line 65",
                    split,
                    StringComparison.Ordinal
                )
        );
        Assert.Equal(Compositions(original), Compositions(migrated));
        Assert.Contains(
            Manual(run),
            todo => todo.Contains("StageExchangeResult was removed", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task CommentThatOneExternalStageHasNoPlaceFor_IsReported_NotDone()
    {
        const string path = "App/logic/CommentedTask.cs";
        var original = Source(
            $$"""
            public class CommentedTask : IServiceTask
            {
                public string Type => "commented";

                public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                    pipeline
                        .Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var handle) // Sent.
                        .HandleReplies(handle, OnReply, OnGone)
                        .Finally(Done);

            {{StageMethods}}

            {{CarryOnExchange}}
            }
            """
        );

        var run = await Run(TestApp.Empty().WithFile(path, original));

        Assert.Contains(
            Manual(run),
            todo =>
                todo.Contains(
                    "CommentedTask.DefineExecute has a comment or preprocessor directive at line 12 between the send "
                        + "at line 12 and its HandleReplies, which one ExternalStage has no place for",
                    StringComparison.Ordinal
                )
        );
        Assert.Equal(Compositions(original), Compositions(ReadMigrated(run, path)));
    }

    [Fact]
    public async Task HandleThatGoesAnywhereElse_IsReported_NotDone()
    {
        const string path = "App/logic/HandleTasks.cs";
        var original = Source(
            $$"""
            public class HelperTask : IServiceTask
            {
                public string Type => "helper";

                public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline)
                {
                    pipeline.Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var handle);
                    Remember(handle);
                    return pipeline.HandleReplies(handle, OnReply, OnGone).Finally(Done);
                }

                private static void Remember(MailboxHandle handle) { }

            {{StageMethods}}

            {{CarryOnExchange}}
            }

            public class DiscardTask : IServiceTask
            {
                public string Type => "discard";

                public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline) =>
                    pipeline.Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out _).Finally(Done);

            {{StageMethods}}

                private Task<ServiceTaskOpeningStageResult> Send(StageContext context, ServiceTaskMailbox mailbox) =>
                    Task.FromResult(ServiceTaskOpeningStageResult.Completed());
            }

            public class LambdaTask : IServiceTask
            {
                public string Type => "lambda";

                public ServiceTaskPipeline DefineExecute(PipelineBuilder pipeline)
                {
                    pipeline.Stage(Send, new MailboxOptions { Timeout = TimeSpan.FromDays(1) }, out var handle);
                    Func<MailboxHandle> later = () => handle;
                    return pipeline.HandleReplies(handle, OnReply, OnGone).Finally(Done);
                }

            {{StageMethods}}

            {{CarryOnExchange}}
            }
            """
        );

        var run = await Run(TestApp.Empty().WithFile(path, original));

        Assert.Equal(Compositions(original), Compositions(ReadMigrated(run, path)));
        var pipelines = Manual(run).Where(static todo => todo.Contains(".DefineExecute has", StringComparison.Ordinal));
        Assert.Collection(
            pipelines,
            helper =>
                Assert.Contains(
                    "the MailboxHandle handle passed to Remember at line 13, so",
                    helper,
                    StringComparison.Ordinal
                ),
            discard =>
                Assert.Contains(
                    "the send at line 39, whose MailboxHandle is discarded, so that nothing handles its replies",
                    discard,
                    StringComparison.Ordinal
                ),
            lambda =>
                Assert.Contains(
                    "the MailboxHandle handle used in a lambda at line 57",
                    lambda,
                    StringComparison.Ordinal
                )
        );
    }
}
