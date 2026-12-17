using System.Reflection;
using System.Runtime.Loader;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade;

public sealed class ProcessTaskLifecycleTests
{
    private const string Id = "csharp.processTaskLifecycle";
    private const string Path = "App/logic/Task.cs";

    // v8's interface, where the three members do nothing by default, and a base class of the library that implements one.
    private static readonly Lazy<CSharpProject> _v8 = new(() =>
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

                    public abstract class LibraryTask
                    {
                        public Task Start(string taskId, Instance instance) => Task.Delay(1);
                    }
                }
                """
            )
        )
    );

    private const string Usings = """
        using System;
        using System.Threading.Tasks;
        using Altinn.App.Core.Internal.Process.ProcessTasks;
        using Altinn.Platform.Storage.Interface.Models;

        """;

    private static Task<UpgradeRun> Run(TestApp app, bool compiled) =>
        UpgradeRun.Of(V8App.Snapshot(app, compiled, () => _v8.Value), new ProcessTaskLifecycle());

    // The usings after the upgrade adds the one for the builder of a pipeline.
    private static readonly string _usingsWithBuilder = Usings.Replace(
        "using Altinn.App.Core.Internal.Process.ProcessTasks;",
        "using Altinn.App.Core.Features.Process;\nusing Altinn.App.Core.Internal.Process.ProcessTasks;",
        StringComparison.Ordinal
    );

    private static TestApp App(string code) => TestApp.Empty().WithFile(Path, Usings + code);

    private static string Stub(string phase, string method, string builder, string exception, string when) =>
        $$"""

                public void Define{{phase}}({{builder}} pipeline)
                {
                    #error Port {{method}} to stages in Define{{phase}} as the comment below says, then remove this line.
                    // v9 no longer calls {{method}}(string taskId, Instance instance). It runs the stages this method
                    // composes {{when}}, inside the process transition and before it commits, and saves and
                    // retries each stage on its own. Port the work in {{method}} to stages here, then delete {{method}}.
                    // - Give each call to another service its own stage, so that a retry repeats only the stage that failed.
                    // - Read and change instance data through context.InstanceDataMutator, not through IDataClient or
                    //   IInstanceClient. The mutator's changes are saved when the stage completes, and later stages see them.
                    // - Make each stage safe to run more than once. context.StepId is the same on every retry of a stage and
                    //   works as an idempotency key for calls to other services.
                    // - Report a failure with StageResult.FailedRetryable or StageResult.FailedPermanent instead of logging
                    //   it and carrying on.
                    // - The task id is context.InstanceDataMutator.Instance.Process.CurrentTask.ElementId.
                    // - Pass each stage as a named method. Its name becomes the step's name in the admin panel.
                    //
                    // pipeline.Stage(FirstStage).Stage(SecondStage);
                    //
                    // private async Task<StageResult> FirstStage(StageContext context)
                    // {
                    //     ...
                    //     return StageResult.Completed();
                    // }

                    throw new {{exception}}("Port {{method}} to stages in Define{{phase}}, then delete the line that throws this exception.");
                }

            """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovesWhatDoesNothingAndAddsADefinitionBesideWhatDoesWork(bool compiled)
    {
        var run = await Run(
            App(
                """
                public class SigningTask : IProcessTask
                {
                    public string Type => "signing";

                    public Task Start(string taskId, Instance instance)
                    {
                        return Task.CompletedTask;
                    }

                    /// <summary>Ends the task.</summary>
                    public Task End(string taskId, Instance instance) => Task.CompletedTask;

                    public async Task Abandon(string taskId, Instance instance)
                    {
                        await Task.Yield();
                    }
                }
                """
            ),
            compiled
        );

        // Without the project, the file writes neither name alone, so both are written with their namespace.
        Assert.Equal(
            (compiled ? _usingsWithBuilder : Usings)
                + """
                public class SigningTask : IProcessTask
                {
                    public string Type => "signing";

                    public async Task Abandon(string taskId, Instance instance)
                    {
                        await Task.Yield();
                    }

                """
                + Stub(
                    "Abandon",
                    "Abandon",
                    compiled
                        ? "PipelineBuilder.Lifecycle"
                        : "Altinn.App.Core.Features.Process.PipelineBuilder.Lifecycle",
                    compiled ? "NotImplementedException" : "System.NotImplementedException",
                    "when the task is abandoned"
                )
                + "}",
            run.Text(Path)
        );
        var findings = run.Step(Id).Findings;
        Assert.Equal(
            [
                ("csharp.rewrite.lifecycle.removeEmpty", FindingKind.Changed, 9, "SigningTask.Start"),
                ("csharp.rewrite.lifecycle.removeEmpty", FindingKind.Changed, 15, "SigningTask.End"),
                ("csharp.rewrite.lifecycle.portToStages", FindingKind.Manual, 17, "SigningTask.Abandon"),
            ],
            findings
                .Select(f => (f.Code, f.Kind, f.Evidence.Single().Line, f.Evidence.Single().Symbol))
                .OrderBy(f => f.Line)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WritesTheBuilderByItsNameWhereTheCodeImportsItsNamespaceOnlyWithTheProject(bool compiled)
    {
        var run = await Run(
            TestApp
                .Empty()
                .WithFile(
                    Path,
                    """
                    using System.Threading.Tasks;
                    using Altinn.App.Core.Features.Process;
                    using Altinn.App.Core.Internal.Process.ProcessTasks;
                    using Altinn.Platform.Storage.Interface.Models;

                    public class StartTask : IProcessTask
                    {
                        public string Type => "start";

                        public Task Start(string taskId, Instance instance) => Task.Delay(1);
                    }
                    """
                ),
            compiled
        );

        var text = run.Text(Path);
        Assert.Contains(
            $"    public void DefineStart({(compiled ? "" : "Altinn.App.Core.Features.Process.")}PipelineBuilder.Lifecycle pipeline)\n",
            text,
            StringComparison.Ordinal
        );
        Assert.Contains(
            $"        throw new {(compiled ? "" : "System.")}NotImplementedException(\"Port Start",
            text,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovesEveryShapeOfDoingNothing(bool compiled)
    {
        var run = await Run(
            App(
                """
                public class IdleTask : IProcessTask
                {
                    public string Type => "idle";

                    public async Task Start(string taskId, Instance instance)
                    {
                        // Nothing to do yet.
                    }

                    public Task End(string taskId, Instance instance)
                    {
                        return System.Threading.Tasks.Task.CompletedTask;
                    }

                    async Task IProcessTask.Abandon(string taskId, Instance instance)
                    {
                        await Task.CompletedTask;
                    }
                }
                """
            ),
            compiled
        );

        Assert.Equal(
            Usings
                + """
                public class IdleTask : IProcessTask
                {
                    public string Type => "idle";
                }
                """,
            run.Text(Path)
        );
        Assert.All(run.Step(Id).Findings, f => Assert.Equal("csharp.rewrite.lifecycle.removeEmpty", f.Code));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KeepsAMethodThatDoesNothingWhenTheAppCallsIt(bool compiled)
    {
        var code = """
            public class CalledTask : IProcessTask
            {
                public string Type => "called";

                public Task Start(string taskId, Instance instance) => Task.CompletedTask;
            }

            public class Caller
            {
                public Task Run(CalledTask task, Instance instance) => task.Start("Task_1", instance);
            }
            """;

        var run = await Run(App(code), compiled);

        Assert.Equal(Usings + code, run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.lifecycle.keepEmpty", finding.Code);
        Assert.Equal(FindingKind.Warning, finding.Kind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MakesAnExplicitImplementationPrivate(bool compiled)
    {
        var run = await Run(
            App(
                """
                public class ExplicitTask : IProcessTask
                {
                    public string Type => "explicit";

                    /// <summary>Starts the task.</summary>
                    Task IProcessTask.Start(string taskId, Instance instance) => Task.Delay(1);
                }
                """
            ),
            compiled
        );

        var text = run.Text(Path);
        Assert.Contains(
            "    /// <summary>Starts the task.</summary>\n    private Task Start(string taskId, Instance instance) => Task.Delay(1);\n",
            text,
            StringComparison.Ordinal
        );
        Assert.Contains("#error Port Start to stages in DefineStart", text, StringComparison.Ordinal);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.lifecycle.portToStages", finding.Code);
        Assert.Contains(
            "stays as the type's own private Start to port from",
            finding.Message,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RenamesAnExplicitImplementationBesideAMethodOfItsSignature(bool compiled)
    {
        var run = await Run(
            App(
                """
                public class TwoStartsTask : IProcessTask
                {
                    public string Type => "two";

                    public Task Start(string taskId, Instance instance) => Task.CompletedTask;

                    Task IProcessTask.Start(string taskId, Instance instance) => Task.Delay(1);
                }
                """
            ),
            compiled
        );

        var text = run.Text(Path);
        Assert.Contains(
            "    private Task RunStart(string taskId, Instance instance) => Task.Delay(1);\n",
            text,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    public Task Start(string taskId, Instance instance) => Task.CompletedTask;\n",
            text,
            StringComparison.Ordinal
        );
        Assert.Contains("#error Port RunStart to stages in DefineStart", text, StringComparison.Ordinal);
        Assert.Contains(
            "private RunStart to port from",
            Assert.Single(run.Step(Id).Findings).Message,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportsADefinitionThatStillThrowsAndChangesNothing(bool compiled)
    {
        var first = await Run(
            App(
                """
                public class ExplicitTask : IProcessTask
                {
                    public string Type => "explicit";

                    Task IProcessTask.End(string taskId, Instance instance) => Task.Delay(1);
                }
                """
            ),
            compiled
        );
        var upgraded = first.Text(Path);

        var run = await Run(TestApp.Empty().WithFile(Path, upgraded), compiled);

        Assert.Equal(upgraded, run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.lifecycle.portToStages", finding.Code);
        Assert.Equal(FindingKind.Manual, finding.Kind);
        Assert.Contains("DefineEnd still throws", finding.Message, StringComparison.Ordinal);
        Assert.Contains("private End", finding.Message, StringComparison.Ordinal);
        Assert.Equal("ExplicitTask.End", finding.Evidence.Single().Symbol);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportsADefinitionThatStillThrowsWhenOnlyTheErrorIsRemoved(bool compiled)
    {
        var first = await Run(
            App(
                """
                public class EndTask : IProcessTask
                {
                    public string Type => "end";

                    public Task End(string taskId, Instance instance) => Task.Delay(1);
                }
                """
            ),
            compiled
        );
        var upgraded = string.Join(
            '\n',
            first.Text(Path).Split('\n').Where(line => !line.TrimStart().StartsWith("#error", StringComparison.Ordinal))
        );

        var run = await Run(TestApp.Empty().WithFile(Path, upgraded), compiled);

        Assert.Equal(upgraded, run.Text(Path));
        Assert.Contains(
            "DefineEnd still throws",
            Assert.Single(run.Step(Id).Findings).Message,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TakesAThrowOfTheAppForAComposedPhase(bool compiled)
    {
        var run = await Run(
            App(
                """
                using Altinn.App.Core.Features.Process;

                public class CustomTask : IProcessTask
                {
                    public string Type => "custom";

                    public Task Start(string taskId, Instance instance) => Task.Delay(1);

                    public void DefineStart(PipelineBuilder.Lifecycle pipeline)
                    {
                        throw new NotImplementedException("Custom initialization");
                    }
                }
                """
            ),
            compiled
        );

        Assert.Equal("csharp.rewrite.lifecycle.keepMethod", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Theory]
    [InlineData(true, "PipelineBuilder.Lifecycle")]
    [InlineData(false, "PipelineBuilder.Lifecycle")]
    [InlineData(true, "global::Altinn.App.Core.Features.Process.PipelineBuilder.Lifecycle")]
    [InlineData(false, "global::Altinn.App.Core.Features.Process.PipelineBuilder.Lifecycle")]
    public async Task KeepsTheMethodOfAPhaseTheTaskComposes(bool compiled, string builder)
    {
        var code = $$"""
            using Altinn.App.Core.Features.Process;

            public class ComposedTask : IProcessTask
            {
                public string Type => "composed";

                public Task Start(string taskId, Instance instance) => Task.Delay(1);

                public void DefineStart({{builder}} pipeline) => pipeline.Stage(Begin);
            }
            """;

        var run = await Run(App(code), compiled);

        Assert.Equal(Usings + code, run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.lifecycle.keepMethod", finding.Code);
        Assert.Contains("composes DefineStart, which runs instead", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "private void DefineStart(PipelineBuilder.Lifecycle pipeline) { }")]
    [InlineData(false, "private void DefineStart(PipelineBuilder.Lifecycle pipeline) { }")]
    [InlineData(true, "public int DefineStart(PipelineBuilder.Lifecycle pipeline) => 0;")]
    [InlineData(false, "public int DefineStart(PipelineBuilder.Lifecycle pipeline) => 0;")]
    public async Task LeavesATaskWithADefinitionThatV9CannotCall(bool compiled, string definition)
    {
        var code = $$"""
            using Altinn.App.Core.Features.Process;

            public class HelperTask : IProcessTask
            {
                public string Type => "helper";

                public Task Start(string taskId, Instance instance) => Task.Delay(1);

                {{definition}}
            }
            """;

        var run = await Run(App(code), compiled);

        Assert.Equal(Usings + code, run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.lifecycle.blocked", finding.Code);
        Assert.Equal(FindingKind.Manual, finding.Kind);
    }

    [Theory]
    [InlineData(true, "public void DefineStart() { }")]
    [InlineData(false, "public void DefineStart() { }")]
    [InlineData(true, "public void DefineStart(Shapes.PipelineBuilder.Lifecycle pipeline) { }")]
    [InlineData(false, "public void DefineStart(Shapes.PipelineBuilder.Lifecycle pipeline) { }")]
    public async Task TakesNoOtherDefineMethodForTheDefinition(bool compiled, string definition)
    {
        var run = await Run(
            App(
                $$"""
                namespace Shapes
                {
                    public abstract class PipelineBuilder
                    {
                        public sealed class Lifecycle { }
                    }
                }

                public class HelperTask : IProcessTask
                {
                    public string Type => "helper";

                    public Task Start(string taskId, Instance instance) => Task.Delay(1);

                    {{definition}}
                }
                """
            ),
            compiled
        );

        Assert.Contains(
            "public void DefineStart(Altinn.App.Core.Features.Process.PipelineBuilder.Lifecycle pipeline)",
            run.Text(Path),
            StringComparison.Ordinal
        );
        Assert.Equal("csharp.rewrite.lifecycle.portToStages", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Fact]
    public async Task AddsTheDefinitionInThePartOfAPartialTaskThatHasTheMethod()
    {
        const string methods = "App/logic/SplitTask.Lifecycle.cs";
        var run = await Run(
            App(
                    """
                    public partial class SplitTask : IProcessTask
                    {
                        public string Type => "split";
                    }
                    """
                )
                .WithFile(
                    methods,
                    Usings
                        + """
                        public partial class SplitTask
                        {
                            public Task Start(string taskId, Instance instance) => Task.Delay(1);
                        }
                        """
                ),
            compiled: false
        );

        Assert.Contains("DefineStart(", run.Text(methods), StringComparison.Ordinal);
        Assert.Equal(AppPath.Parse(methods), Assert.Single(run.Step(Id).Findings).Evidence.Single().Path);
    }

    [Fact]
    public async Task AddsTheDefinitionInTheBaseClassThatImplementsThePhase()
    {
        const string basePath = "App/logic/BaseTask.cs";
        var run = await Run(
            App(
                    """
                    public class DerivedTask : BaseTask, IProcessTask
                    {
                        public string Type => "derived";
                    }
                    """
                )
                .WithFile(
                    basePath,
                    Usings
                        + """
                        public abstract class BaseTask
                        {
                            public Task Start(string taskId, Instance instance) => Task.Delay(1);
                        }
                        """
                ),
            compiled: true
        );

        Assert.Contains("DefineStart(", run.Text(basePath), StringComparison.Ordinal);
        Assert.DoesNotContain("DefineStart(", run.Text(Path), StringComparison.Ordinal);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.lifecycle.portToStages", finding.Code);
        Assert.Contains("DerivedTask implements IProcessTask through it", finding.Message, StringComparison.Ordinal);
        Assert.Equal([new Evidence(AppPath.Parse(basePath), 7, "BaseTask.Start")], finding.Evidence);
    }

    [Fact]
    public async Task ReportsATaskThatMayInheritThePhasesWithoutTheProject()
    {
        var code = """
            public abstract class BaseTask
            {
                public Task Start(string taskId, Instance instance) => Task.Delay(1);
            }

            public class DerivedTask : BaseTask, IProcessTask
            {
                public string Type => "derived";
            }
            """;

        var run = await Run(App(code), compiled: false);

        Assert.Equal(Usings + code, run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.lifecycle.mayInherit", finding.Code);
        Assert.Equal(FindingKind.Manual, finding.Kind);
    }

    [Fact]
    public async Task ReportsATaskThatInheritsThePhaseFromTheLibrary()
    {
        var code = """
            public class DerivedTask : LibraryTask, IProcessTask
            {
                public string Type => "derived";
            }
            """;

        var run = await Run(App(code), compiled: true);

        Assert.Equal(Usings + code, run.Text(Path));
        Assert.Equal("csharp.rewrite.lifecycle.external", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesATaskWithoutV8Methods(bool compiled)
    {
        var run = await Run(
            App(
                """
                public class PlainTask : IProcessTask
                {
                    public string Type => "plain";

                    private Task Start(string taskId, Instance instance) => Task.Delay(1);
                }
                """
            ),
            compiled
        );

        Assert.Empty(run.Step(Id).Findings);
        Assert.Empty(run.Step(Id).ChangedFiles);
    }

    [Theory]
    [InlineData(
        """
            using System.Threading.Tasks;
            using Altinn.Platform.Storage.Interface.Models;

            public interface IProcessTask
            {
                Task Start(string taskId, Instance instance);
            }

            public class OwnTask : IProcessTask
            {
                public Task Start(string taskId, Instance instance) => Task.Delay(1);
            }
            """
    )]
    [InlineData(
        """
            using System.Threading.Tasks;
            using Altinn.Platform.Storage.Interface.Models;

            public class OwnTask : IProcessTask
            {
                public Task Start(string taskId, Instance instance) => Task.Delay(1);
            }
            """
    )]
    public async Task ReportsATaskOfAnInterfaceThatMayBeAnotherWithoutTheProject(string code)
    {
        var run = await Run(TestApp.Empty().WithFile(Path, code), compiled: false);

        Assert.Equal(code, run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.lifecycle.ambiguous", finding.Code);
        Assert.Equal(FindingKind.Manual, finding.Kind);
    }

    [Fact]
    public async Task LeavesATaskOfTheAppsOwnInterfaceWithTheProject()
    {
        var code = """
            using System.Threading.Tasks;
            using Altinn.Platform.Storage.Interface.Models;

            public interface IProcessTask
            {
                Task Start(string taskId, Instance instance);
            }

            public class OwnTask : IProcessTask
            {
                public Task Start(string taskId, Instance instance) => Task.Delay(1);
            }
            """;

        var run = await Run(TestApp.Empty().WithFile(Path, code), compiled: true);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    private const string V9StubSource = """
        #nullable enable
        using System;
        using System.Threading.Tasks;
        using Altinn.App.Core.Features;
        using Altinn.App.Core.Features.Process;
        using Altinn.Platform.Storage.Interface.Models;

        namespace Altinn.Platform.Storage.Interface.Models
        {
            public class Instance { }
        }

        namespace Altinn.App.Core.Features
        {
            public interface IInstanceDataMutator
            {
                Instance Instance { get; }
            }
        }

        namespace Altinn.App.Core.Features.Process
        {
            public sealed class StageContext
            {
                public required IInstanceDataMutator InstanceDataMutator { get; init; }
            }

            public abstract class StageResult
            {
                public static StageResult Completed() => throw new NotImplementedException();
            }

            public sealed record ProcessStepOptions { }

            public abstract class PipelineBuilder
            {
                private PipelineBuilder() { }

                public sealed class Lifecycle : PipelineBuilder
                {
                    public Lifecycle Stage(
                        Func<StageContext, Task<StageResult>> work,
                        ProcessStepOptions? options = null
                    ) => this;
                }
            }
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

    private static readonly Lazy<CSharpProject> _v9 = new(() =>
        TestProject.Referencing(("Altinn.App.Core", V9StubSource))
    );

    private static void AssertCompilesAgainstV9ExceptPortStubs(UpgradeRun run, int stubs, params string[] paths)
    {
        var errors = UpgradedApp.Errors(run, _v9.Value.WithoutCode, paths);
        Assert.True(
            errors.All(static error => error.Id == "CS1029") && errors.Count == stubs,
            $"Expected only the errors of {stubs} port stub(s) against v9:\n" + string.Join("\n", errors)
        );
    }

    private static Exception? ComposeAgainstV9(string source, string taskType, string definition)
    {
        var token = TestContext.Current.CancellationToken;
        var baseCompilation = TestProject.Referencing().WithoutCode;
        var compilation = UpgradedApp.Compile(
            baseCompilation,
            [
                CSharpSyntaxTree.ParseText(V9StubSource, path: "V9Stub.cs", cancellationToken: token),
                CSharpSyntaxTree.ParseText(source, path: Path, cancellationToken: token),
            ]
        );
        using var image = new MemoryStream();
        var emit = compilation.Emit(image, cancellationToken: token);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext(nameof(ComposeAgainstV9), isCollectible: true);
        try
        {
            var assembly = context.LoadFromStream(image);
            var type = assembly.GetType(taskType, throwOnError: true, ignoreCase: false);
            var builder = assembly.GetType(
                "Altinn.App.Core.Features.Process.PipelineBuilder+Lifecycle",
                throwOnError: true,
                ignoreCase: false
            );
            Assert.NotNull(type);
            Assert.NotNull(builder);
            var method = type.GetMethod(definition);
            Assert.NotNull(method);
            try
            {
                method.Invoke(Activator.CreateInstance(type), [Activator.CreateInstance(builder)]);
                return null;
            }
            catch (TargetInvocationException e)
            {
                return e.InnerException;
            }
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public async Task PortStubWithOnlyItsErrorRemovedCompilesAgainstV9AndThrowsWhenComposed()
    {
        var first = await Run(
            App(
                """
                public class SigningTask : IProcessTask
                {
                    public string Type => "signing";

                    public Task Start(string taskId, Instance instance) => Task.CompletedTask;

                    public async Task Abandon(string taskId, Instance instance)
                    {
                        await Task.Yield();
                    }
                }
                """
            ),
            compiled: false
        );
        AssertCompilesAgainstV9ExceptPortStubs(first, 1, Path);

        var migrated = first.Text(Path);
        var error = Assert.Single(
            migrated.Split('\n'),
            static line => line.TrimStart().StartsWith("#error", StringComparison.Ordinal)
        );
        var withoutError = migrated.Replace(error + "\n", "", StringComparison.Ordinal);

        var thrown = Assert.IsType<NotImplementedException>(
            ComposeAgainstV9(withoutError, "SigningTask", "DefineAbandon")
        );
        Assert.Equal(
            "Port Abandon to stages in DefineAbandon, then delete the line that throws this exception.",
            thrown.Message
        );
        var rerun = await Run(TestApp.Empty().WithFile(Path, withoutError), compiled: false);
        var finding = Assert.Single(rerun.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.lifecycle.portToStages", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains("DefineAbandon still throws", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExplicitBesideImplicitAndInheritedPortStubsCompileAgainstV9AndStayPendingOnSyntaxRerun()
    {
        const string basePath = "App/logic/BaseTask.cs";
        const string twoStartsPath = "App/logic/TwoStartsTask.cs";
        var app = App(
                """
                public class DerivedTask : BaseTask, IProcessTask
                {
                    public string Type => "derived";
                }
                """
            )
            .WithFile(
                basePath,
                Usings
                    + """
                    public abstract class BaseTask
                    {
                        public Task Start(string taskId, Instance instance) => Task.Delay(1);
                    }
                    """
            )
            .WithFile(
                twoStartsPath,
                Usings
                    + """
                    public class TwoStartsTask : IProcessTask
                    {
                        public string Type => "two";

                        public Task Start(string taskId, Instance instance) => Task.CompletedTask;

                        Task IProcessTask.Start(string taskId, Instance instance) => Task.Delay(1);
                    }
                    """
            );

        var first = await Run(app, compiled: true);
        AssertCompilesAgainstV9ExceptPortStubs(first, 2, Path, basePath, twoStartsPath);

        // A resumed upgrade runs without a compilation because #error prevents it.
        var rerun = await UpgradeRun.Of(first.Result.Given(V8Code.Analysis, null), new ProcessTaskLifecycle());
        Assert.Equal(first.Text(basePath), rerun.Text(basePath));
        Assert.Equal(first.Text(twoStartsPath), rerun.Text(twoStartsPath));
        var findings = rerun.Step(Id).Findings;
        Assert.Equal(2, findings.Count);
        Assert.Contains(
            findings,
            f =>
                f.Code == "csharp.rewrite.lifecycle.portToStages"
                && f.Evidence.Single().Symbol == "TwoStartsTask.Start"
                && f.Message.Contains("private RunStart", StringComparison.Ordinal)
        );
        Assert.Contains(
            findings,
            f =>
                f.Code == "csharp.rewrite.lifecycle.portToStages"
                && f.Evidence.Single().Symbol == "BaseTask.Start"
                && f.Message.Contains("DerivedTask", StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RenamesAnExplicitImplementationBesideAPrivateHelperOfTheSameName(bool compiled)
    {
        var run = await Run(
            App(
                """
                public class Handler : IProcessTask
                {
                    public string Type => "custom";

                    Task IProcessTask.Start(string id, Instance instance) => Start(id, instance);

                    private Task Start(string id, Instance instance) => Task.Delay(1);
                }
                """
            ),
            compiled
        );

        var text = run.Text(Path);
        Assert.Contains(
            "    private Task RunStart(string id, Instance instance) => Start(id, instance);\n",
            text,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "    private Task Start(string id, Instance instance) => Task.Delay(1);\n",
            text,
            StringComparison.Ordinal
        );
        Assert.Contains("#error Port RunStart to stages in DefineStart", text, StringComparison.Ordinal);
        Assert.Contains(
            "private RunStart to port from",
            Assert.Single(run.Step(Id).Findings).Message,
            StringComparison.Ordinal
        );
        AssertCompilesAgainstV9ExceptPortStubs(run, 1, Path);
    }
}
