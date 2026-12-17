using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// Covers the port of a v8 <c>IServiceTask.Execute(ServiceTaskContext)</c> to a v9 pipeline of one stage. The
/// contract is that the common v8 shape builds against v9 once the upgrade's C# steps have run, and that a shape the
/// port cannot take whole is left as it is and reported. Most cases run both with a semantic model (the app compiled
/// against v8) and without.
/// </summary>
public sealed class ServiceTaskExecuteTests
{
    private const string V8Namespace = "Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks";
    private const string V9Namespace = "Altinn.App.Core.Features.Process";

    private readonly HashSet<AppPath> _notCompiled = [];
    private TestApp _app = TestApp.Empty();

    private string Write(string path, string content, bool inProject = true)
    {
        _app = _app.WithFile(path, content.ReplaceLineEndings("\n"));
        if (!inProject)
            _notCompiled.Add(AppPath.Parse(path));
        return path;
    }

    private static readonly Lazy<CSharpProject> _v8Sdk = new(static () =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                #nullable enable
                using System.Threading;
                using System.Threading.Tasks;
                using Altinn.App.Core.Features;
                using Altinn.App.Core.Internal.Process.ProcessTasks;

                namespace Altinn.App.Core.Features
                {
                    public interface IInstanceDataMutator
                    {
                        object? Instance { get; }
                    }
                }

                namespace Altinn.App.Core.Internal.Process.ProcessTasks
                {
                    public interface IProcessTask
                    {
                        string Type { get; }
                    }
                }

                namespace Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks
                {
                    public interface IServiceTask : IProcessTask
                    {
                        Task<ServiceTaskResult> Execute(ServiceTaskContext context);
                    }

                    public sealed record ServiceTaskContext
                    {
                        public required IInstanceDataMutator InstanceDataMutator { get; init; }

                        public CancellationToken CancellationToken { get; init; }
                    }

                    public abstract record ServiceTaskResult
                    {
                        public static ServiceTaskSuccessResult Success() => new();

                        public static ServiceTaskFailedResult FailedAbortProcessNext() => new();

                        public static ServiceTaskFailedResult FailedContinueProcessNext(string? action = "reject") => new();
                    }

                    public sealed record ServiceTaskSuccessResult : ServiceTaskResult;

                    public sealed record ServiceTaskFailedResult : ServiceTaskResult;
                }
                """
            )
        )
    );

    private static readonly Lazy<CSharpProject> _v9Sdk = new(static () =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                #nullable enable
                using System;
                using System.Threading;
                using System.Threading.Tasks;
                using Altinn.App.Core.Features;
                using Altinn.App.Core.Internal.Process.ProcessTasks;

                namespace Altinn.App.Core.Features
                {
                    public interface IInstanceDataMutator
                    {
                        object? Instance { get; }
                    }
                }

                namespace Altinn.App.Core.Internal.Process.ProcessTasks
                {
                    public interface IProcessTask
                    {
                        string Type { get; }
                    }
                }

                namespace Altinn.App.Core.Features.Process
                {
                    public interface IServiceTask : IProcessTask
                    {
                        void DefineExecute(PipelineBuilder.ServiceTask pipeline);
                    }

                    public sealed record StageContext
                    {
                        public required IInstanceDataMutator InstanceDataMutator { get; init; }

                        public CancellationToken CancellationToken { get; init; }

                        public required Guid StepId { get; init; }
                    }

                    public abstract record ServiceTaskResult
                    {
                        public static ServiceTaskResult Completed() => throw new NotImplementedException();

                        public static ServiceTaskResult EndTask(string? action = null) => throw new NotImplementedException();

                        public static ServiceTaskResult FailedPermanent(string errorMessage) =>
                            throw new NotImplementedException();
                    }

                    public sealed record ProcessStepOptions;

                    public abstract class PipelineBuilder
                    {
                        private PipelineBuilder() { }

                        public sealed class ServiceTask : PipelineBuilder
                        {
                            public ServiceTask Stage(
                                Func<StageContext, Task<ServiceTaskResult>> work,
                                ProcessStepOptions? options = null
                            ) => this;
                        }
                    }
                }
                """
            )
        )
    );

    /// <summary>
    /// The v8 shape of the service task in the service-task test app.
    /// </summary>
    private const string FailServiceTask = $$"""
        using System.Threading.Tasks;
        using {{V8Namespace}};

        namespace Altinn.App.Code;

        public class FailServiceTask : IServiceTask
        {
            public string Type => "fail";

            /// <summary>Fails when the form asks it to.</summary>
            public async Task<ServiceTaskResult> Execute(ServiceTaskContext context)
            {
                await Task.Yield();
                if (context.InstanceDataMutator.Instance is null)
                {
                    return ServiceTaskResult.FailedAbortProcessNext();
                }

                return ServiceTaskResult.Success();
            }
        }
        """;

    private Task<UpgradeRun> Run(bool semantic, params IMigration[] after) =>
        UpgradeRun.Of(
            V8App.Snapshot(
                _app,
                semantic,
                () => new CSharpProject(_v8Sdk.Value.ParseOptions, _v8Sdk.Value.WithoutCode, _notCompiled)
            ),
            [new ServiceTaskExecute(), .. after]
        );

    private async Task<IReadOnlyList<Evidence>> LeftResults(bool semantic)
    {
        var run = await Run(semantic, new RemovedApis(RemovedProcessApis.ServiceTaskResults));
        return [.. run.Step("csharp.removedApis").Findings.SelectMany(finding => finding.Evidence)];
    }

    private static Evidence At(string path, int line, string symbol) => new(AppPath.Parse(path), line, symbol);

    /// <summary>
    /// Runs the port with the other migrations a ported task relies on, the move of the namespace and the rename of
    /// <c>ServiceTaskResult.Success</c> to <c>EndTask</c>, and compiles the result against v9.
    /// </summary>
    private async Task AssertCompilesAgainstV9(bool semantic)
    {
        var run = await Run(
            semantic,
            new MovedNamespaces(
                "csharp.serviceTaskNamespace",
                "IServiceTask namespace",
                V8Code.Files,
                (V8Namespace, V9Namespace)
            ),
            new PreviewPipelines()
        );
        UpgradedApp.AssertCompiles(run, _v9Sdk.Value.WithoutCode, _app.Paths);
    }

    private static IEnumerable<Finding> Of(UpgradeRun run, FindingKind kind) =>
        run.Findings.Where(finding => finding.Kind == kind);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PortsExecuteToOneStage(bool semantic)
    {
        var path = Write("App/Code/FailServiceTask.cs", FailServiceTask);
        var run = await Run(semantic);

        Assert.Equal(
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class FailServiceTask : IServiceTask
            {
                public string Type => "fail";

                public void DefineExecute(PipelineBuilder.ServiceTask pipeline) => pipeline.Stage(Execute);

                /// <summary>Fails when the form asks it to.</summary>
                public async Task<ServiceTaskResult> Execute(StageContext context)
                {
                    await Task.Yield();
                    if (context.InstanceDataMutator.Instance is null)
                    {
                        return ServiceTaskResult.FailedPermanent("FailServiceTask failed.");
                    }

                    return ServiceTaskResult.Success();
                }
            }
            """,
            run.Text(path)
        );
        var ported = Assert.Single(Of(run, FindingKind.Changed));
        Assert.Equal([At(path, 11, "FailServiceTask.Execute")], ported.Evidence);
        Assert.Equal(
            [At(path, 18, "FailedPermanent")],
            run.Findings.Single(finding => finding.Code.EndsWith("abortConverted", StringComparison.Ordinal)).Evidence
        );
        Assert.Empty(Of(run, FindingKind.Manual));
        await AssertCompilesAgainstV9(semantic);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MakesAnExplicitImplementationTheTypesOwnMethod(bool semantic)
    {
        var path = Write(
            "App/Code/ExplicitTask.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class ExplicitTask : IServiceTask
            {
                public string Type => "explicit";

                async Task<ServiceTaskResult> IServiceTask.Execute(ServiceTaskContext context)
                {
                    await Task.Yield();
                    return ServiceTaskResult.Success();
                }
            }
            """
        );
        var run = await Run(semantic);

        var text = run.Text(path);
        Assert.Contains(
            """
                public void DefineExecute(PipelineBuilder.ServiceTask pipeline) => pipeline.Stage(Execute);

                private async Task<ServiceTaskResult> Execute(StageContext context)
            """,
            text
        );
        await AssertCompilesAgainstV9(semantic);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RenamesTheContextInHelpersAndAddsTheUsingAFileLacks(bool semantic)
    {
        var task = Write(
            "App/Code/QualifiedTask.cs",
            $$"""
            using System.Threading.Tasks;

            namespace Altinn.App.Code;

            public class QualifiedTask : {{V8Namespace}}.IServiceTask
            {
                public string Type => "qualified";

                public Task<{{V8Namespace}}.ServiceTaskResult> Execute({{V8Namespace}}.ServiceTaskContext context) =>
                    Helpers.Run(context);
            }
            """
        );
        var helpers = Write(
            "App/Code/Helpers.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public static class Helpers
            {
                public static Task<ServiceTaskResult> Run(ServiceTaskContext context) =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
            }
            """
        );

        var run = await Run(semantic);

        var ported = run.Text(task);
        Assert.StartsWith($"using {V9Namespace};\nusing System.Threading.Tasks;\n", ported, StringComparison.Ordinal);
        Assert.Contains($"Execute({V9Namespace}.StageContext context)", ported, StringComparison.Ordinal);
        Assert.Contains("Run(StageContext context)", run.Text(helpers), StringComparison.Ordinal);
        Assert.Contains(
            run.Findings,
            finding => finding.Message == "ServiceTaskContext is StageContext in App/Code/Helpers.cs."
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APortedTaskThatHandsTheContextToAHelperCompiles(bool semantic)
    {
        Write(
            "App/Code/HelperTask.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class HelperTask : IServiceTask
            {
                public string Type => "helper";

                public Task<ServiceTaskResult> Execute(ServiceTaskContext context) => Run(context);

                private static Task<ServiceTaskResult> Run(ServiceTaskContext context) =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
            }
            """
        );
        await AssertCompilesAgainstV9(semantic);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesAVirtualExecuteAndReportsIt(bool semantic)
    {
        var path = Write(
            "App/Code/BaseTask.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class BaseTask : IServiceTask
            {
                public virtual string Type => "base";

                public virtual Task<ServiceTaskResult> Execute(ServiceTaskContext context) =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
            }
            """
        );

        var run = await Run(semantic);

        var todo = Assert.Single(Of(run, FindingKind.Manual));
        Assert.Equal([At(path, 10, "BaseTask.Execute")], todo.Evidence);
        Assert.Contains("override or inherit", todo.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("DefineExecute", run.Text(path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportsATaskThatInheritsExecute()
    {
        Write(
            "App/Code/Tasks.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public abstract class TaskBase
            {
                public Task<ServiceTaskResult> Execute(ServiceTaskContext context) =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
            }

            public class DerivedTask : TaskBase, IServiceTask
            {
                public string Type => "derived";
            }
            """
        );

        var run = await Run(semantic: true);

        var todo = Assert.Single(Of(run, FindingKind.Manual));
        Assert.Contains("DerivedTask implements IServiceTask.Execute through TaskBase.Execute", todo.Message);
        Assert.DoesNotContain("DefineExecute", run.Text("App/Code/Tasks.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DoesNotReportATaskThatInheritsAPortedExecute()
    {
        Write(
            "App/Code/Tasks.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class TaskBase : IServiceTask
            {
                public virtual string Type => "base";

                public Task<ServiceTaskResult> Execute(ServiceTaskContext context) =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
            }

            public class DerivedTask : TaskBase, IServiceTask
            {
                public override string Type => "derived";
            }
            """
        );
        var run = await Run(semantic: true);

        Assert.Empty(Of(run, FindingKind.Manual));
        await AssertCompilesAgainstV9(semantic: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KeepsTheDocCommentOfAnExplicitExecuteWithAnAttributeOnce(bool semantic)
    {
        var path = Write(
            "App/Code/ExplicitTask.cs",
            $$"""
            using System;
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class ExplicitTask : IServiceTask
            {
                public string Type => "explicit";

                /// <summary>Does the work.</summary>
                [Obsolete("Use the pipeline.")]
                Task<ServiceTaskResult> IServiceTask.Execute(ServiceTaskContext context) =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
            }
            """
        );

        var run = await Run(semantic);

        Assert.Contains(
            """
                /// <summary>Does the work.</summary>
                [Obsolete("Use the pipeline.")]
                private Task<ServiceTaskResult> Execute(StageContext context) =>
            """,
            run.Text(path).ReplaceLineEndings("\n"),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KeepsAnAliasOfTheContext(bool semantic)
    {
        Write(
            "App/Code/AliasTask.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class AliasTask : IServiceTask
            {
                public string Type => "alias";

                public Task<ServiceTaskResult> Execute(ServiceTaskContext context) => AliasHelper.Run(context);
            }
            """
        );
        Write(
            "App/Code/AliasHelper.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};
            using ServiceTaskContext = {{V8Namespace}}.ServiceTaskContext;

            namespace Altinn.App.Code;

            public static class AliasHelper
            {
                public static Task<ServiceTaskResult> Run(ServiceTaskContext context) =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
            }
            """
        );
        await AssertCompilesAgainstV9(semantic);
    }

    [Fact]
    public async Task LeavesAPropertyNamedLikeTheContextWithoutACompilation()
    {
        var path = Write(
            "App/Code/Holder.cs",
            $$"""
            using System.Threading;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class Holder(ServiceTaskContext context)
            {
                private ServiceTaskContext ServiceTaskContext { get; } = context;

                public CancellationToken Token => ServiceTaskContext.CancellationToken;
            }
            """
        );

        var run = await Run(semantic: false);

        var text = run.Text(path);
        Assert.Contains("private StageContext ServiceTaskContext { get; }", text, StringComparison.Ordinal);
        Assert.Contains("=> ServiceTaskContext.CancellationToken;", text, StringComparison.Ordinal);
        Assert.Equal([At(path, 10, "ServiceTaskContext")], Assert.Single(Of(run, FindingKind.Manual)).Evidence);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportsATaskThatRunsAnotherTasksExecute(bool semantic)
    {
        Write(
            "App/Code/CompositeTask.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class CompositeTask(IServiceTask inner) : IServiceTask
            {
                public string Type => "composite";

                public Task<ServiceTaskResult> Execute(ServiceTaskContext context) => inner.Execute(context);
            }
            """
        );

        var run = await Run(semantic);

        var todo = Assert.Single(Of(run, FindingKind.Manual));
        Assert.Equal([At("App/Code/CompositeTask.cs", 10, "Execute")], todo.Evidence);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportsATaskThatRunsAnotherTasksExecuteThroughAnyReceiver(bool semantic)
    {
        Write(
            "App/Code/Composites.cs",
            $$"""
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class FieldTask(IServiceTask inner) : IServiceTask
            {
                private readonly IServiceTask _inner = inner;

                public string Type => "field";

                public Task<ServiceTaskResult> Execute(ServiceTaskContext context) => this._inner.Execute(context);
            }

            public class AllTask(IEnumerable<IServiceTask> tasks) : IServiceTask
            {
                public string Type => "all";

                public async Task<ServiceTaskResult> Execute(ServiceTaskContext context)
                {
                    foreach (var task in tasks)
                        await task.Execute(context);
                    return ServiceTaskResult.Success();
                }
            }
            """
        );

        var run = await Run(semantic);

        var todo = Assert.Single(Of(run, FindingKind.Manual));
        Assert.Equal(
            [At("App/Code/Composites.cs", 13, "Execute"), At("App/Code/Composites.cs", 23, "Execute")],
            todo.Evidence
        );
    }

    [Fact]
    public async Task LeavesAnExecuteCallOnTheAppsOwnTypeWithoutACompilation()
    {
        Write(
            "App/Code/Runner.cs",
            $$"""
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class Job
            {
                public void Execute(string input) { }
            }

            public class Runner
            {
                public void Register(IServiceTask task) { }

                public void Run(Job task, string context) => task.Execute(context);
            }
            """
        );

        var run = await Run(semantic: false);

        Assert.Empty(Of(run, FindingKind.Manual));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportsATaskThatCreatesAContext(bool semantic)
    {
        Write(
            "App/Code/Starter.cs",
            $$"""
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public static class Starter
            {
                public static object Copy(ServiceTaskContext from) =>
                    new ServiceTaskContext { InstanceDataMutator = from.InstanceDataMutator };
            }
            """
        );

        var run = await Run(semantic);

        var todo = Assert.Single(Of(run, FindingKind.Manual));
        Assert.Equal([At("App/Code/Starter.cs", 8, "ServiceTaskContext")], todo.Evidence);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesAPartialTaskWithAnExecuteInEachPart(bool semantic)
    {
        var path = Write(
            "App/Code/PartialTask.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public partial class PartialTask : IServiceTask
            {
                public string Type => "partial";

                Task<ServiceTaskResult> IServiceTask.Execute(ServiceTaskContext context) => Run();
            }

            public partial class PartialTask
            {
                public Task<ServiceTaskResult> Execute(ServiceTaskContext context) => Run();

                private static Task<ServiceTaskResult> Run() =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
            }
            """
        );

        var run = await Run(semantic);

        Assert.Contains(
            Of(run, FindingKind.Manual),
            todo => todo.Message.Contains("more than one Execute with one parameter", StringComparison.Ordinal)
        );
        Assert.DoesNotContain("DefineExecute", run.Text(path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NamesTheBuilderInFullWhenTheAppHasAPipelineBuilder()
    {
        var path = Write(
            "App/Code/ShadowedTask.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class PipelineBuilder;

            public class ShadowedTask : IServiceTask
            {
                public string Type => "shadowed";

                public Task<ServiceTaskResult> Execute(ServiceTaskContext context) =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
            }
            """
        );
        var run = await Run(semantic: true);

        Assert.Contains(
            "DefineExecute(Altinn.App.Core.Features.Process.PipelineBuilder.ServiceTask pipeline)",
            run.Text(path),
            StringComparison.Ordinal
        );
        await AssertCompilesAgainstV9(semantic: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddsTheUsingWhenOnlyAnotherNamespaceBlockHasIt(bool semantic)
    {
        var path = Write(
            "App/Code/Tasks.cs",
            $$"""
            using System.Threading.Tasks;

            namespace Altinn.App.Helpers
            {
                using {{V8Namespace}};

                public static class Results
                {
                    public static ServiceTaskResult Done() => ServiceTaskResult.Success();
                }
            }

            namespace Altinn.App.Code
            {
                public class QualifiedTask : {{V8Namespace}}.IServiceTask
                {
                    public string Type => "qualified";

                    public Task<{{V8Namespace}}.ServiceTaskResult> Execute({{V8Namespace}}.ServiceTaskContext context) =>
                        Task.FromResult(Altinn.App.Helpers.Results.Done());
                }
            }
            """
        );
        var run = await Run(semantic);

        Assert.StartsWith(
            $"using {V9Namespace};\nusing System.Threading.Tasks;\n",
            run.Text(path),
            StringComparison.Ordinal
        );
        await AssertCompilesAgainstV9(semantic);
    }

    [Fact]
    public async Task TheReportReportsAQualifiedFailedCallInAFileOutsideTheCompilation()
    {
        Write("App/Code/FailServiceTask.cs", FailServiceTask);
        Write(
            "App/Code/Excluded.cs",
            """
            namespace Altinn.App.Code;

            public static class Excluded
            {
                public static object Retry() => ServiceTaskResult.Failed(new ServiceTaskErrorHandling());
            }
            """,
            inProject: false
        );

        var left = await LeftResults(semantic: true);

        Assert.Contains(At("App/Code/Excluded.cs", 5, "ServiceTaskResult.Failed"), left);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NamesTheStageContextInFullWhenTheAppHasOne(bool semantic)
    {
        var path = Write(
            "App/Code/OwnContextTask.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class StageContext;

            public class OwnContextTask : IServiceTask
            {
                public string Type => "own-context";

                public Task<ServiceTaskResult> Execute(ServiceTaskContext context) =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
            }
            """
        );
        var run = await Run(semantic);

        Assert.Contains(
            "Execute(Altinn.App.Core.Features.Process.StageContext context)",
            run.Text(path),
            StringComparison.Ordinal
        );
        await AssertCompilesAgainstV9(semantic);
    }

    [Fact]
    public async Task LeavesAFactoryCallThroughAnAliasOfTheAppsOwnTypeWithoutACompilation()
    {
        var path = Write(
            "App/Code/Results.cs",
            """
            using ServiceTaskResult = Altinn.App.Code.AppResult;

            namespace Altinn.App.Code;

            public static class Results
            {
                public static object Abort() => ServiceTaskResult.FailedAbortProcessNext();
            }
            """
        );

        var run = await Run(semantic: false);

        Assert.Contains("ServiceTaskResult.FailedAbortProcessNext()", run.Text(path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeavesAFactoryCallThroughAGlobalAliasInAnotherFileWithoutACompilation()
    {
        Write("App/Code/Aliases.cs", "global using ServiceTaskResult = Altinn.App.Code.AppResult;\n");
        var path = Write(
            "App/Code/Results.cs",
            """
            namespace Altinn.App.Code;

            public static class Results
            {
                public static object Abort() => ServiceTaskResult.FailedAbortProcessNext();
            }
            """
        );

        var run = await Run(semantic: false);

        Assert.Contains("ServiceTaskResult.FailedAbortProcessNext()", run.Text(path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GroupsThePartsOfATaskWhoseNamespaceIsWrittenWithAnAtWithoutACompilation()
    {
        Write(
            "App/Code/First.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.First;

            public partial class Work : IServiceTask
            {
                public string Type => "work";

                Task<ServiceTaskResult> IServiceTask.Execute(ServiceTaskContext context) => Run();
            }
            """
        );
        var second = Write(
            "App/Code/Second.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.@First;

            public partial class Work
            {
                public Task<ServiceTaskResult> Execute(ServiceTaskContext context) => Run();

                private static Task<ServiceTaskResult> Run() =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
            }
            """
        );

        var run = await Run(semantic: false);

        Assert.Contains(
            Of(run, FindingKind.Manual),
            todo => todo.Message.Contains("more than one Execute with one parameter", StringComparison.Ordinal)
        );
        Assert.DoesNotContain("DefineExecute", run.Text(second), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheReportReportsAnAbortCallTheMigrationLeftAtItsLine()
    {
        Write("App/Code/FailServiceTask.cs", FailServiceTask);
        Write(
            "App/Code/Excluded.cs",
            $$"""
            using {{V8Namespace}};
            using static {{V8Namespace}}.ServiceTaskResult;

            namespace Altinn.App.Code;

            public static class Excluded
            {
                public static object Abort() => ServiceTaskResult.FailedAbortProcessNext();

                public static object Again() =>
                    FailedAbortProcessNext();
            }
            """,
            inProject: false
        );

        var left = await LeftResults(semantic: true);

        Assert.Equal([At("App/Code/Excluded.cs", 11, "FailedAbortProcessNext")], left);
    }

    [Fact]
    public async Task TheReportLeavesOutAPortedAbortCallBesideTheAppsOwnOfThatName()
    {
        Write(
            "App/Code/Results.cs",
            $$"""
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public static class Own
            {
                public static object FailedAbortProcessNext() => new();
            }

            public static class Results
            {
                public static ServiceTaskResult Abort() => ServiceTaskResult.FailedAbortProcessNext();

                public static object Other() => Own.FailedAbortProcessNext();
            }
            """
        );
        var left = await LeftResults(semantic: true);

        Assert.Empty(left);
    }

    [Fact]
    public async Task LeavesAFactoryCallThroughAMemberNamedLikeTheResultWithoutACompilation()
    {
        var path = Write(
            "App/Code/Holder.cs",
            """
            namespace Altinn.App.Code;

            public class AppResult
            {
                public object FailedAbortProcessNext() => this;
            }

            public class Holder
            {
                public AppResult ServiceTaskResult { get; } = new();

                public object Abort() => ServiceTaskResult.FailedAbortProcessNext();
            }
            """
        );

        var run = await Run(semantic: false);

        Assert.Contains("ServiceTaskResult.FailedAbortProcessNext()", run.Text(path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeavesAFactoryCallThroughAPatternVariableNamedLikeTheResultWithoutACompilation()
    {
        var path = Write(
            "App/Code/Matcher.cs",
            """
            namespace Altinn.App.Code;

            public class AppResult
            {
                public object FailedAbortProcessNext() => this;
            }

            public static class Matcher
            {
                public static object Abort(object value) =>
                    value is AppResult ServiceTaskResult ? ServiceTaskResult.FailedAbortProcessNext() : value;
            }
            """
        );

        var run = await Run(semantic: false);

        Assert.Contains("ServiceTaskResult.FailedAbortProcessNext()", run.Text(path), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MovesAQualifiedResultFactoryCallToV9(bool semantic)
    {
        var path = Write(
            "App/Code/QualifiedTask.cs",
            $$"""
            using System.Threading.Tasks;

            namespace Altinn.App.Code;

            public class QualifiedTask : {{V8Namespace}}.IServiceTask
            {
                public string Type => "qualified";

                public Task<{{V8Namespace}}.ServiceTaskResult> Execute({{V8Namespace}}.ServiceTaskContext context) =>
                    Task.FromResult<{{V8Namespace}}.ServiceTaskResult>({{V8Namespace}}.ServiceTaskResult.Success());
            }
            """
        );
        var run = await Run(semantic);

        Assert.DoesNotContain(V8Namespace, run.Text(path), StringComparison.Ordinal);
        await AssertCompilesAgainstV9(semantic);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NamesTheStageContextInFullWhenTheAppHasAnAliasOfThatName(bool semantic)
    {
        Write("App/Code/Aliases.cs", "global using StageContext = System.String;\n");
        var path = Write(
            "App/Code/PlainTask.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class PlainTask : IServiceTask
            {
                public string Type => "plain";

                public Task<ServiceTaskResult> Execute(ServiceTaskContext context) =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
            }
            """
        );
        var run = await Run(semantic);

        Assert.Contains(
            "Execute(Altinn.App.Core.Features.Process.StageContext context)",
            run.Text(path),
            StringComparison.Ordinal
        );
        await AssertCompilesAgainstV9(semantic);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesATaskWithAnAbortCallUnderIf(bool semantic)
    {
        var path = Write(
            "App/Code/DebugTask.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class DebugTask : IServiceTask
            {
                public string Type => "debug";

                public Task<ServiceTaskResult> Execute(ServiceTaskContext context)
                {
            #if NOT_DEFINED
                    return Task.FromResult<ServiceTaskResult>(ServiceTaskResult.FailedAbortProcessNext());
            #endif
                    return Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
                }
            }
            """
        );

        var run = await Run(semantic);

        var todo = Assert.Single(Of(run, FindingKind.Manual));
        Assert.Contains("under #if", todo.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("DefineExecute", run.Text(path), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportsTheContextInCodeUnderIfOutsideATask(bool semantic)
    {
        Write(
            "App/Code/Helper.cs",
            $$"""
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public static class Helper
            {
            #if NOT_DEFINED
                public static object Copy(ServiceTaskContext context) => context;
            #endif
                public static object Same(ServiceTaskContext context) => context;
            }
            """
        );

        var run = await Run(semantic);

        Assert.Contains(
            Of(run, FindingKind.Manual),
            todo =>
                todo.Code.EndsWith("underIf", StringComparison.Ordinal)
                && todo.Evidence.SequenceEqual([At("App/Code/Helper.cs", 8, "")])
        );
    }

    [Fact]
    public async Task TheReportReportsAnAbortCallLeftBesideAPortedOneOnItsLine()
    {
        Write("App/Code/FailServiceTask.cs", FailServiceTask);
        Write(
            "App/Code/Excluded.cs",
            $$"""
            using {{V8Namespace}};
            using static {{V8Namespace}}.ServiceTaskResult;

            namespace Altinn.App.Code;

            public static class Excluded
            {
                public static object Both() => Pick(ServiceTaskResult.FailedAbortProcessNext(), FailedAbortProcessNext());

                private static object Pick(object first, object second) => first;
            }
            """,
            inProject: false
        );

        var left = await LeftResults(semantic: true);

        Assert.Equal([At("App/Code/Excluded.cs", 8, "FailedAbortProcessNext")], left);
    }

    [Fact]
    public async Task PortsPartialTasksOfTheSameNameInDifferentNamespacesWithoutACompilation()
    {
        string Task(string ns) =>
            $$"""
                using System.Threading.Tasks;
                using {{V8Namespace}};

                namespace {{ns}};

                public partial class Work : IServiceTask
                {
                    public string Type => "{{ns}}";

                    public Task<ServiceTaskResult> Execute(ServiceTaskContext context) =>
                        Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
                }
                """;
        var first = Write("App/Code/First.cs", Task("Altinn.App.First"));
        var second = Write("App/Code/Second.cs", Task("Altinn.App.Second"));

        var run = await Run(semantic: false);

        Assert.Empty(Of(run, FindingKind.Manual));
        Assert.Contains("DefineExecute", run.Text(first), StringComparison.Ordinal);
        Assert.Contains("DefineExecute", run.Text(second), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenamesTheContextBesideANamespaceThatAliasesItWithoutACompilation()
    {
        var path = Write(
            "App/Code/Blocks.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Aliased
            {
                using ServiceTaskContext = {{V8Namespace}}.ServiceTaskContext;

                public static class Helper
                {
                    public static object Context(ServiceTaskContext context) => context;
                }
            }

            namespace Altinn.App.Code
            {
                public static class Other
                {
                    public static object Context(ServiceTaskContext context) => context;
                }
            }
            """
        );

        var run = await Run(semantic: false);

        var text = run.Text(path);
        Assert.Contains(
            "public static object Context(ServiceTaskContext context) => context;",
            text,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "public static object Context(StageContext context) => context;",
            text,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesATaskWithAFieldNamedDefineExecute(bool semantic)
    {
        var path = Write(
            "App/Code/FieldTask.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class FieldTask : IServiceTask
            {
                private readonly int DefineExecute = 1;

                public string Type => "field" + DefineExecute;

                public Task<ServiceTaskResult> Execute(ServiceTaskContext context) =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
            }
            """
        );

        var run = await Run(semantic);

        Assert.Contains(
            Of(run, FindingKind.Manual),
            todo => todo.Message.Contains("It declares a DefineExecute already.", StringComparison.Ordinal)
        );
        Assert.DoesNotContain("pipeline", run.Text(path), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesATaskWithAnExecuteUnderIf(bool semantic)
    {
        var path = Write(
            "App/Code/ConditionalTask.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class ConditionalTask : IServiceTask
            {
                public string Type => "conditional";

            #if USE_ALTERNATE
                public Task<ServiceTaskResult> Execute(ServiceTaskContext context) =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
            #else
                public Task<ServiceTaskResult> Execute(ServiceTaskContext context) =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
            #endif
            }
            """
        );

        var run = await Run(semantic);

        Assert.Contains(
            Of(run, FindingKind.Manual),
            todo => todo.Message.Contains("under #if", StringComparison.Ordinal)
        );
        Assert.DoesNotContain("DefineExecute", run.Text(path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheReportReportsOnlyWhatThePortLeft()
    {
        Write(
            "App/Code/MixedTask.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class MixedTask : IServiceTask
            {
                public string Type => "mixed";

                public Task<ServiceTaskResult> Execute(ServiceTaskContext context) =>
                    Task.FromResult<ServiceTaskResult>(
                        context.InstanceDataMutator.Instance is null
                            ? ServiceTaskResult.FailedAbortProcessNext()
                            : ServiceTaskResult.FailedContinueProcessNext()
                    );
            }
            """
        );
        var left = await LeftResults(semantic: true);

        Assert.Equal([At("App/Code/MixedTask.cs", 14, "FailedContinueProcessNext")], left);
    }

    [Fact]
    public async Task LeavesAnExecuteCallWithAContextOnTheAppsOwnTypeWithoutACompilation()
    {
        Write(
            "App/Code/Runner.cs",
            $$"""
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class Job
            {
                public void Execute(ServiceTaskContext input) { }
            }

            public class Runner
            {
                public void Run(Job task, ServiceTaskContext context) => task.Execute(context);
            }
            """
        );

        var run = await Run(semantic: false);

        Assert.Empty(Of(run, FindingKind.Manual));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportsATaskThatCreatesAContextWithATargetTypedNew(bool semantic)
    {
        Write(
            "App/Code/Starter.cs",
            $$"""
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public static class Starter
            {
                public static ServiceTaskContext Copy(ServiceTaskContext from) =>
                    new() { InstanceDataMutator = from.InstanceDataMutator };
            }
            """
        );

        var run = await Run(semantic);

        var todo = Assert.Single(Of(run, FindingKind.Manual));
        Assert.Equal([At("App/Code/Starter.cs", 8, "ServiceTaskContext")], todo.Evidence);
    }

    [Fact]
    public async Task LeavesAFactoryCallThroughARangeVariableNamedLikeTheResultWithoutACompilation()
    {
        var path = Write(
            "App/Code/Query.cs",
            """
            using System.Linq;

            namespace Altinn.App.Code;

            public record Entry
            {
                public int FailedAbortProcessNext() => 1;

                public int FailedPermanent(string reason) => 2;

                public static int Run(Entry[] entries) =>
                    (from ServiceTaskResult in entries select ServiceTaskResult.FailedAbortProcessNext()).First();
            }
            """
        );

        var run = await Run(semantic: false);

        Assert.Contains("select ServiceTaskResult.FailedAbortProcessNext()", run.Text(path), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheReportReportsAHelperThatDeclaresAResultTypeV9DoesNotHave(bool semantic)
    {
        Write(
            "App/Code/Helper.cs",
            $$"""
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public static class Helper
            {
                public static ServiceTaskFailedResult Abort() => ServiceTaskResult.FailedAbortProcessNext();
            }
            """
        );
        var left = await LeftResults(semantic);

        Assert.Equal([At("App/Code/Helper.cs", 7, "ServiceTaskFailedResult")], left);
    }

    [Theory]
    [InlineData("worker.Execute(context)")]
    [InlineData("new Worker().Execute(context)")]
    public async Task LeavesAnExecuteCallOnTheAppsOwnTypeInAPrimaryConstructorOrNewWithoutACompilation(string call)
    {
        Write(
            "App/Code/WorkerTask.cs",
            $$"""
            using System.Threading.Tasks;
            using {{V8Namespace}};

            namespace Altinn.App.Code;

            public class Worker
            {
                public Task<ServiceTaskResult> Execute(ServiceTaskContext context) =>
                    Task.FromResult<ServiceTaskResult>(ServiceTaskResult.Success());
            }

            public class WorkerTask(Worker worker) : IServiceTask
            {
                public string Type => "worker";

                public Task<ServiceTaskResult> Execute(ServiceTaskContext context) => {{call}};
            }
            """
        );

        var run = await Run(semantic: false);
        Assert.Empty(Of(run, FindingKind.Manual));
        await AssertCompilesAgainstV9(semantic: false);
    }
}
