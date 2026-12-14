using System.Text.RegularExpressions;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Microsoft.CodeAnalysis;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Covers the port of a v8 <c>IServiceTask.Execute(ServiceTaskContext)</c> to a v9 pipeline of one stage. The
/// contract is that the common v8 shape builds against v9 once the upgrade's C# steps have run, and that a shape the
/// port cannot take whole is left as it is and reported. Most cases run both with a semantic model (the app compiled
/// against v8) and without.
/// </summary>
public sealed class ServiceTaskExecuteMigrationTests : IDisposable
{
    private const string V8Namespace = "Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks";
    private const string V9Namespace = "Altinn.App.Core.Features.Process";

    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private string AppFolder => Path.Combine(_app.Root, "App");

    private string Write(string relativePath, string content) =>
        _app.Write(relativePath, content.ReplaceLineEndings("\n"));

    private static readonly Lazy<MetadataReference> _v8Sdk = new(static () =>
        SemanticScannerFactory.EmitStubAssembly(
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
    );

    private static readonly Lazy<MetadataReference> _v9Sdk = new(static () =>
        SemanticScannerFactory.EmitStubAssembly(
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

    private CSharpSourceScanner Scanner(bool semantic) =>
        semantic ? SemanticScannerFactory.CreateScanner(AppFolder, _v8Sdk.Value) : new(AppFolder);

    private static MigrationResult Migrate(CSharpSourceScanner scanner) =>
        new ServiceTaskExecuteMigration(scanner).Migrate(TestContext.Current.CancellationToken);

    /// <summary>
    /// The upgrade's other steps that a ported task relies on: the namespace move, and the rename of
    /// <c>ServiceTaskResult.Success</c> to <c>EndTask</c>.
    /// </summary>
    private static void RunFollowingSteps(CSharpSourceScanner scanner)
    {
        using var outputScope = UpgradeConsole.Use(TextWriter.Null, TextWriter.Null);
        new UsingNamespaceMigration(scanner).Migrate(V8Namespace, V9Namespace, new Regex(@"\.cs$"));
        new PreviewPipelineMigration(scanner).Migrate(TestContext.Current.CancellationToken);
    }

    private void AssertCompilesAgainstV9()
    {
        var errors = SemanticScannerFactory.CompileErrors(AppFolder, _v9Sdk.Value);
        Assert.True(errors.Count == 0, "Expected the app to compile against v9:\n" + string.Join("\n", errors));
    }

    /// <summary>The texts of the messages with the status, with the file paths in them written with '/'.</summary>
    private static IEnumerable<string> Texts(MigrationResult result, UpgradeMessageStatus status) =>
        result
            .Messages.Where(message => message.Status == status)
            .Select(static message => message.Text.Replace('\\', '/'));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PortsExecuteToOneStage(bool semantic)
    {
        var path = Write("Code/FailServiceTask.cs", FailServiceTask);
        var scanner = Scanner(semantic);

        var result = Migrate(scanner);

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
            File.ReadAllText(path)
        );
        Assert.Contains(Texts(result, UpgradeMessageStatus.Ok), text => text.Contains("FailServiceTask.Execute"));
        Assert.Contains(
            Texts(result, UpgradeMessageStatus.Warning),
            text =>
                text.Contains("FailedAbortProcessNext", StringComparison.Ordinal)
                && text.Contains("Code/FailServiceTask.cs:18", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(result.Messages, message => message.Status == UpgradeMessageStatus.Todo);

        RunFollowingSteps(scanner);
        AssertCompilesAgainstV9();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SecondRunChangesNothing(bool semantic)
    {
        var path = Write("Code/FailServiceTask.cs", FailServiceTask);
        Migrate(Scanner(semantic));
        var ported = File.ReadAllText(path);

        var result = Migrate(new CSharpSourceScanner(AppFolder));

        Assert.Equal(ported, File.ReadAllText(path));
        Assert.Empty(result.Messages);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MakesAnExplicitImplementationTheTypesOwnMethod(bool semantic)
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
        var scanner = Scanner(semantic);

        Migrate(scanner);

        var text = File.ReadAllText(path);
        Assert.Contains(
            """
                public void DefineExecute(PipelineBuilder.ServiceTask pipeline) => pipeline.Stage(Execute);

                private async Task<ServiceTaskResult> Execute(StageContext context)
            """,
            text
        );
        RunFollowingSteps(scanner);
        AssertCompilesAgainstV9();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RenamesTheContextInHelpersAndAddsTheUsingAFileLacks(bool semantic)
    {
        var task = Write(
            "Code/QualifiedTask.cs",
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
            "Code/Helpers.cs",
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

        var result = Migrate(Scanner(semantic));

        var ported = File.ReadAllText(task);
        Assert.StartsWith($"using System.Threading.Tasks;\nusing {V9Namespace};\n", ported, StringComparison.Ordinal);
        Assert.Contains($"Execute({V9Namespace}.StageContext context)", ported, StringComparison.Ordinal);
        Assert.Contains("Run(StageContext context)", File.ReadAllText(helpers), StringComparison.Ordinal);
        Assert.Contains(
            Texts(result, UpgradeMessageStatus.Ok),
            text => text == "Code/Helpers.cs: ServiceTaskContext is StageContext"
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APortedTaskThatHandsTheContextToAHelperCompiles(bool semantic)
    {
        Write(
            "Code/HelperTask.cs",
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
        var scanner = Scanner(semantic);

        Migrate(scanner);

        RunFollowingSteps(scanner);
        AssertCompilesAgainstV9();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LeavesAVirtualExecuteAndReportsIt(bool semantic)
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

        var result = Migrate(Scanner(semantic));

        var todo = Assert.Single(Texts(result, UpgradeMessageStatus.Todo));
        Assert.Contains("Code/BaseTask.cs:10: BaseTask.Execute was not ported", todo, StringComparison.Ordinal);
        Assert.Contains("override or inherit", todo, StringComparison.Ordinal);
        Assert.DoesNotContain("DefineExecute", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsATaskThatInheritsExecute()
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

        var result = Migrate(Scanner(semantic: true));

        var todo = Assert.Single(Texts(result, UpgradeMessageStatus.Todo));
        Assert.Contains("DerivedTask implements IServiceTask.Execute through TaskBase.Execute", todo);
        Assert.DoesNotContain(result.Messages, message => message.Text.Contains("DefineExecute added"));
    }

    [Fact]
    public void DoesNotReportATaskThatInheritsAPortedExecute()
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
        var scanner = Scanner(semantic: true);

        var result = Migrate(scanner);

        Assert.Empty(Texts(result, UpgradeMessageStatus.Todo));
        RunFollowingSteps(scanner);
        AssertCompilesAgainstV9();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeepsTheDocCommentOfAnExplicitExecuteWithAnAttributeOnce(bool semantic)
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

        Migrate(Scanner(semantic));

        Assert.Contains(
            """
                /// <summary>Does the work.</summary>
                [Obsolete("Use the pipeline.")]
                private Task<ServiceTaskResult> Execute(StageContext context) =>
            """,
            File.ReadAllText(path).ReplaceLineEndings("\n"),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeepsAnAliasOfTheContext(bool semantic)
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
        var scanner = Scanner(semantic);

        Migrate(scanner);

        RunFollowingSteps(scanner);
        AssertCompilesAgainstV9();
    }

    [Fact]
    public void LeavesAPropertyNamedLikeTheContextWithoutACompilation()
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

        var result = Migrate(Scanner(semantic: false));

        var text = File.ReadAllText(path);
        Assert.Contains("private StageContext ServiceTaskContext { get; }", text, StringComparison.Ordinal);
        Assert.Contains("=> ServiceTaskContext.CancellationToken;", text, StringComparison.Ordinal);
        Assert.StartsWith(
            "App/Code/Holder.cs:10: ServiceTaskContext here may be the v8 type",
            Assert.Single(Texts(result, UpgradeMessageStatus.Todo)),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReportsATaskThatRunsAnotherTasksExecute(bool semantic)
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

        var result = Migrate(Scanner(semantic));

        var todo = Assert.Single(Texts(result, UpgradeMessageStatus.Todo));
        Assert.StartsWith("App/Code/CompositeTask.cs:10: creates a ServiceTaskContext", todo, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReportsATaskThatRunsAnotherTasksExecuteThroughAnyReceiver(bool semantic)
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

        var result = Migrate(Scanner(semantic));

        var todo = Assert.Single(Texts(result, UpgradeMessageStatus.Todo));
        Assert.StartsWith(
            "App/Code/Composites.cs:13, App/Code/Composites.cs:23: creates a ServiceTaskContext",
            todo,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void LeavesAnExecuteCallOnTheAppsOwnTypeWithoutACompilation()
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

        var result = Migrate(Scanner(semantic: false));

        Assert.Empty(Texts(result, UpgradeMessageStatus.Todo));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReportsATaskThatCreatesAContext(bool semantic)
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

        var result = Migrate(Scanner(semantic));

        var todo = Assert.Single(Texts(result, UpgradeMessageStatus.Todo));
        Assert.StartsWith("App/Code/Starter.cs:8: creates a ServiceTaskContext", todo, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LeavesAPartialTaskWithAnExecuteInEachPart(bool semantic)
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

        var result = Migrate(Scanner(semantic));

        Assert.Contains(
            Texts(result, UpgradeMessageStatus.Todo),
            todo => todo.Contains("more than one Execute with one parameter", StringComparison.Ordinal)
        );
        Assert.DoesNotContain("DefineExecute", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void NamesTheBuilderInFullWhenTheAppHasAPipelineBuilder()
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
        var scanner = Scanner(semantic: true);

        Migrate(scanner);

        Assert.Contains(
            "DefineExecute(global::Altinn.App.Core.Features.Process.PipelineBuilder.ServiceTask pipeline)",
            File.ReadAllText(path),
            StringComparison.Ordinal
        );
        RunFollowingSteps(scanner);
        AssertCompilesAgainstV9();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AddsTheUsingWhenOnlyAnotherNamespaceBlockHasIt(bool semantic)
    {
        var path = Write(
            "Code/Tasks.cs",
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
        var scanner = Scanner(semantic);

        Migrate(scanner);

        Assert.StartsWith(
            $"using System.Threading.Tasks;\nusing {V9Namespace};\n",
            File.ReadAllText(path),
            StringComparison.Ordinal
        );
        RunFollowingSteps(scanner);
        AssertCompilesAgainstV9();
    }

    [Fact]
    public void TheResultDetectorReportsAQualifiedFailedCallInAFileOutsideTheCompilation()
    {
        Write("App/Code/FailServiceTask.cs", FailServiceTask);
        var scanner = Scanner(semantic: true);
        Write(
            "App/Code/Excluded.cs",
            """
            namespace Altinn.App.Code;

            public static class Excluded
            {
                public static object Retry() => ServiceTaskResult.Failed(new ServiceTaskErrorHandling());
            }
            """
        );

        Migrate(scanner);
        var result = new ServiceTaskResultApiDetector(scanner.PristineView, liveView: scanner).Detect();

        Assert.Contains(
            Texts(result, UpgradeMessageStatus.Warning),
            text => text.Contains("App/Code/Excluded.cs:5: ServiceTaskResult.Failed", StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NamesTheStageContextInFullWhenTheAppHasOne(bool semantic)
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
        var scanner = Scanner(semantic);

        Migrate(scanner);

        Assert.Contains(
            "Execute(global::Altinn.App.Core.Features.Process.StageContext context)",
            File.ReadAllText(path),
            StringComparison.Ordinal
        );
        RunFollowingSteps(scanner);
        AssertCompilesAgainstV9();
    }

    [Fact]
    public void LeavesAFactoryCallThroughAnAliasOfTheAppsOwnTypeWithoutACompilation()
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

        Migrate(Scanner(semantic: false));

        Assert.Contains("ServiceTaskResult.FailedAbortProcessNext()", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void LeavesAFactoryCallThroughAGlobalAliasInAnotherFileWithoutACompilation()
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

        Migrate(Scanner(semantic: false));

        Assert.Contains("ServiceTaskResult.FailedAbortProcessNext()", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void GroupsThePartsOfATaskWhoseNamespaceIsWrittenWithAnAtWithoutACompilation()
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

        var result = Migrate(Scanner(semantic: false));

        Assert.Contains(
            Texts(result, UpgradeMessageStatus.Todo),
            todo => todo.Contains("more than one Execute with one parameter", StringComparison.Ordinal)
        );
        Assert.DoesNotContain("DefineExecute", File.ReadAllText(second), StringComparison.Ordinal);
    }

    [Fact]
    public void TheResultDetectorReportsAnAbortCallTheMigrationLeftAtItsLine()
    {
        Write("App/Code/FailServiceTask.cs", FailServiceTask);
        var scanner = Scanner(semantic: true);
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
            """
        );

        Migrate(scanner);
        var result = new ServiceTaskResultApiDetector(scanner.PristineView, liveView: scanner).Detect();

        var warnings = Texts(result, UpgradeMessageStatus.Warning)
            .Where(text => text.Contains("Excluded.cs", StringComparison.Ordinal))
            .ToList();
        Assert.Contains(
            warnings,
            text => text.Contains("App/Code/Excluded.cs:11: FailedAbortProcessNext", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(warnings, text => text.Contains("App/Code/Excluded.cs:8:", StringComparison.Ordinal));
    }

    [Fact]
    public void TheResultDetectorLeavesOutAPortedAbortCallBesideTheAppsOwnOfThatName()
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
        var scanner = Scanner(semantic: true);

        Migrate(scanner);
        var result = new ServiceTaskResultApiDetector(scanner.PristineView, liveView: scanner).Detect();

        Assert.DoesNotContain(
            Texts(result, UpgradeMessageStatus.Warning),
            text => text.Contains("Results.cs", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void LeavesAFactoryCallThroughAMemberNamedLikeTheResultWithoutACompilation()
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

        Migrate(Scanner(semantic: false));

        Assert.Contains("ServiceTaskResult.FailedAbortProcessNext()", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void LeavesAFactoryCallThroughAPatternVariableNamedLikeTheResultWithoutACompilation()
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

        Migrate(Scanner(semantic: false));

        Assert.Contains("ServiceTaskResult.FailedAbortProcessNext()", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MovesAQualifiedResultFactoryCallToV9(bool semantic)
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
        var scanner = Scanner(semantic);

        Migrate(scanner);

        Assert.DoesNotContain(V8Namespace, File.ReadAllText(path), StringComparison.Ordinal);
        RunFollowingSteps(scanner);
        AssertCompilesAgainstV9();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NamesTheStageContextInFullWhenTheAppHasAnAliasOfThatName(bool semantic)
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
        var scanner = Scanner(semantic);

        Migrate(scanner);

        Assert.Contains(
            "Execute(global::Altinn.App.Core.Features.Process.StageContext context)",
            File.ReadAllText(path),
            StringComparison.Ordinal
        );
        RunFollowingSteps(scanner);
        AssertCompilesAgainstV9();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LeavesATaskWithAnAbortCallUnderIf(bool semantic)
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

        var result = Migrate(Scanner(semantic));

        var todo = Assert.Single(Texts(result, UpgradeMessageStatus.Todo));
        Assert.Contains("under #if", todo, StringComparison.Ordinal);
        Assert.DoesNotContain("DefineExecute", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReportsTheContextInCodeUnderIfOutsideATask(bool semantic)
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

        var result = Migrate(Scanner(semantic));

        Assert.Contains(
            Texts(result, UpgradeMessageStatus.Todo),
            todo => todo.StartsWith("App/Code/Helper.cs:8: code under #if", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void TheResultDetectorReportsAnAbortCallLeftBesideAPortedOneOnItsLine()
    {
        Write("App/Code/FailServiceTask.cs", FailServiceTask);
        var scanner = Scanner(semantic: true);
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
            """
        );

        Migrate(scanner);
        var result = new ServiceTaskResultApiDetector(scanner.PristineView, liveView: scanner).Detect();

        Assert.Contains(
            Texts(result, UpgradeMessageStatus.Warning),
            text => text.Contains("App/Code/Excluded.cs:8: FailedAbortProcessNext", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void PortsPartialTasksOfTheSameNameInDifferentNamespacesWithoutACompilation()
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

        var result = Migrate(Scanner(semantic: false));

        Assert.Empty(Texts(result, UpgradeMessageStatus.Todo));
        Assert.Contains("DefineExecute", File.ReadAllText(first), StringComparison.Ordinal);
        Assert.Contains("DefineExecute", File.ReadAllText(second), StringComparison.Ordinal);
    }

    [Fact]
    public void RenamesTheContextBesideANamespaceThatAliasesItWithoutACompilation()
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

        Migrate(Scanner(semantic: false));

        var text = File.ReadAllText(path);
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
    public void LeavesATaskWithAFieldNamedDefineExecute(bool semantic)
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

        var result = Migrate(Scanner(semantic));

        Assert.Contains(
            Texts(result, UpgradeMessageStatus.Todo),
            todo => todo.Contains("It declares a DefineExecute already.", StringComparison.Ordinal)
        );
        Assert.DoesNotContain("pipeline", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LeavesATaskWithAnExecuteUnderIf(bool semantic)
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

        var result = Migrate(Scanner(semantic));

        Assert.Contains(
            Texts(result, UpgradeMessageStatus.Todo),
            todo => todo.Contains("under #if", StringComparison.Ordinal)
        );
        Assert.DoesNotContain("DefineExecute", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void TheResultDetectorReportsOnlyWhatThePortLeft()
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
        var scanner = Scanner(semantic: true);

        Migrate(scanner);
        var result = new ServiceTaskResultApiDetector(scanner.PristineView, liveView: scanner).Detect();

        var warnings = Texts(result, UpgradeMessageStatus.Warning).ToList();
        Assert.Contains(
            warnings,
            text => text.EndsWith("App/Code/MixedTask.cs:16: FailedContinueProcessNext", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(warnings, text => text.Contains("FailedAbortProcessNext", StringComparison.Ordinal));
    }

    [Fact]
    public void LeavesAnExecuteCallWithAContextOnTheAppsOwnTypeWithoutACompilation()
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

        var result = Migrate(Scanner(semantic: false));

        Assert.Empty(Texts(result, UpgradeMessageStatus.Todo));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReportsATaskThatCreatesAContextWithATargetTypedNew(bool semantic)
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

        var result = Migrate(Scanner(semantic));

        var todo = Assert.Single(Texts(result, UpgradeMessageStatus.Todo));
        Assert.StartsWith("App/Code/Starter.cs:8: creates a ServiceTaskContext", todo, StringComparison.Ordinal);
    }

    [Fact]
    public void LeavesAFactoryCallThroughARangeVariableNamedLikeTheResultWithoutACompilation()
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

        Migrate(Scanner(semantic: false));

        Assert.Contains(
            "select ServiceTaskResult.FailedAbortProcessNext()",
            File.ReadAllText(path),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheResultDetectorReportsAHelperThatDeclaresAResultTypeV9DoesNotHave(bool semantic)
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
        var scanner = Scanner(semantic);

        Migrate(scanner);
        var result = new ServiceTaskResultApiDetector(scanner.PristineView, liveView: scanner).Detect();

        Assert.Contains(
            Texts(result, UpgradeMessageStatus.Warning),
            text =>
                text.Contains("App/Code/Helper.cs:7: ", StringComparison.Ordinal)
                && text.Contains("ServiceTaskFailedResult", StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData("worker.Execute(context)")]
    [InlineData("new Worker().Execute(context)")]
    public void LeavesAnExecuteCallOnTheAppsOwnTypeInAPrimaryConstructorOrNewWithoutACompilation(string call)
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

        var scanner = Scanner(semantic: false);
        var result = Migrate(scanner);
        RunFollowingSteps(scanner);

        Assert.Empty(Texts(result, UpgradeMessageStatus.Todo));
        AssertCompilesAgainstV9();
    }
}
