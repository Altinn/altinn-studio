using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade.Hooks;

internal sealed record Advice(string Text, string Status);

internal sealed record HookResult(UpgradeRun Run)
{
    public string Text(string path) => Run.Text("App/" + path);

    public IEnumerable<string> Warnings =>
        Run.Findings.Where(f => f.Kind == FindingKind.Warning).Select(f => f.Message);
    public IEnumerable<string> Todos => Run.Findings.Where(f => f.Kind == FindingKind.Manual).Select(f => f.Message);
    public IEnumerable<Advice> Messages =>
        Run
            .Findings.Where(f => f.Kind is FindingKind.Warning or FindingKind.Manual or FindingKind.Info)
            .Select(f => new Advice(
                f.Message,
                f.Kind switch
                {
                    FindingKind.Warning => "WARN",
                    FindingKind.Manual => "TODO",
                    _ => "INFO",
                }
            ));

    public void Compiles(CSharpProject project)
    {
        var trees = Run
            .Result.Paths.Where(p => p.Value.EndsWith(".cs", StringComparison.Ordinal))
            .Select(p =>
                CSharpSyntaxTree.ParseText(
                    Run.Text(p.Value),
                    path: p.Value,
                    cancellationToken: TestContext.Current.CancellationToken
                )
            )
            .ToArray();
        // The upgrade brings these namespaces into every file, as global usings of the project.
        var globalUsings = CSharpSyntaxTree.ParseText(
            string.Concat(TypeNames.AtHandAfterTheUpgrade.Select(ns => $"global using {ns};\n")),
            path: "GlobalUsings.g.cs",
            cancellationToken: TestContext.Current.CancellationToken
        );
        var compilation = project.WithoutCode.AddSyntaxTrees(trees.Append(globalUsings));
        if (
            trees.Any(tree =>
                tree.GetRoot(TestContext.Current.CancellationToken)
                    .DescendantNodes()
                    .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.GlobalStatementSyntax>()
                    .Any()
            )
        )
            compilation = compilation.WithOptions(compilation.Options.WithOutputKind(OutputKind.ConsoleApplication));
        var errors = compilation
            .GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.True(errors.Length == 0, string.Join("\n", errors.Select(e => e.ToString())));
    }
}

internal static class HookExamples
{
    public const string IOnTaskStartingHandler = "IOnTaskStartingHandler";
    public const string IOnTaskEndingHandler = "IOnTaskEndingHandler";
    public const string IOnTaskAbandoningHandler = "IOnTaskAbandoningHandler";
    public const string IOnProcessEndedHandler = "IOnProcessEndedHandler";
    public const string OnTaskStartingContext = "OnTaskStartingContext";
    public const string OnTaskEndingContext = "OnTaskEndingContext";
    public const string OnTaskAbandoningContext = "OnTaskAbandoningContext";
    public const string OnProcessEndedContext = "OnProcessEndedContext";
    public const string HandlerResult = "HandlerResult";
    public const string IInstanceDataMutator = "IInstanceDataMutator";

    /// <summary>The usings a fixture's hook class needs; the v8 app template has no implicit usings.</summary>
    public const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading.Tasks;
        using Altinn.App.Core.Features;
        using Altinn.Platform.Storage.Interface.Models;
        using Microsoft.Extensions.Logging;
        """;

    private static string Source(bool v9)
    {
        var v8Hooks = """
            namespace Altinn.App.Core.Features
            {
                using Altinn.Platform.Storage.Interface.Models;

                public interface IProcessTaskStart
                {
                    Task Start(string taskId, Instance instance, Dictionary<string, string>? prefill);
                }

                public interface IProcessTaskEnd
                {
                    Task End(string taskId, Instance instance);
                }

                public interface IProcessTaskAbandon
                {
                    Task Abandon(string taskId, Instance instance);
                }

                public interface IProcessEnd
                {
                    Task End(Instance instance, List<InstanceEvent>? events);
                }
            }
            """;
        var v9Hooks = """
            namespace Altinn.App.Core.Features.Process
            {
                public abstract record HandlerResult
                {
                    public static SuccessfulHandlerResult Success() => new();

                    public static FailedHandlerResult FailedPermanent(string errorMessage) => new() { ErrorMessage = errorMessage };
                }

                public sealed record SuccessfulHandlerResult : HandlerResult;

                public sealed record FailedHandlerResult : HandlerResult
                {
                    internal FailedHandlerResult() { }

                    public required string ErrorMessage { get; init; }
                }

                public interface IOnTaskStartingHandler
                {
                    bool ShouldRunForTask(string taskId);

                    Task<HandlerResult> Execute(OnTaskStartingContext context);
                }

                public interface IOnTaskEndingHandler
                {
                    bool ShouldRunForTask(string taskId);

                    Task<HandlerResult> Execute(OnTaskEndingContext context);
                }

                public interface IOnTaskAbandoningHandler
                {
                    bool ShouldRunForTask(string taskId);

                    Task<HandlerResult> Execute(OnTaskAbandoningContext context);
                }

                public interface IOnProcessEndedHandler
                {
                    Task<HandlerResult> Execute(OnProcessEndedContext context);
                }

                public sealed class OnTaskStartingContext
                {
                    public required string TaskId { get; init; }
                    public required IInstanceDataMutator InstanceDataMutator { get; init; }
                }

                public sealed class OnTaskEndingContext
                {
                    public required string TaskId { get; init; }
                    public required IInstanceDataMutator InstanceDataMutator { get; init; }
                }

                public sealed class OnTaskAbandoningContext
                {
                    public required string TaskId { get; init; }
                    public required IInstanceDataMutator InstanceDataMutator { get; init; }
                }

                public sealed class OnProcessEndedContext
                {
                    public required IInstanceDataMutator InstanceDataMutator { get; init; }
                }
            }
            """;
        return $$"""
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Net.Http;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;

            namespace Altinn.App.Core.Helpers
            {
                public class ServiceException : Exception
                {
                    public ServiceException(System.Net.HttpStatusCode statusCode, string message) : base(message) { }
                }
            }

            namespace Altinn.Platform.Storage.Interface.Models
            {
                public class Instance
                {
                    public string Id { get; set; } = "";
                    public InstanceOwner InstanceOwner { get; set; } = new();
                    public ProcessState Process { get; set; } = new();
                    public List<DataElement> Data { get; set; } = new();
                    public Dictionary<string, string?>? DataValues { get; set; }
                }

                public class InstanceOwner
                {
                    public string PartyId { get; set; } = "";
                }

                public class ProcessState
                {
                    public ProcessElementInfo CurrentTask { get; set; } = new();
                }

                public class ProcessElementInfo
                {
                    public string ElementId { get; set; } = "";
                }

                public class DataElement
                {
                    public string Id { get; set; } = "";
                    public string DataType { get; set; } = "";
                }

                public class InstanceEvent { }
            }

            namespace Altinn.App.Core.Features
            {
                using Altinn.Platform.Storage.Interface.Models;

                public interface IInstanceDataAccessor
                {
                    Instance Instance { get; }
                }

                public interface IInstanceDataMutator : IInstanceDataAccessor { }
            }

            namespace Altinn.App.Core.Internal.Data
            {
                using Altinn.Platform.Storage.Interface.Models;

                public interface IDataClient
                {
                    Task<object> GetFormData(Instance instance, DataElement dataElement);

                    Task<DataElement> UpdateFormData(Instance instance, object data, DataElement dataElement);
                }

                public static class DataClientExtensions
                {
                    public static Task<T> GetFormData<T>(this IDataClient client, Instance instance, DataElement dataElement) =>
                        Task.FromResult(default(T)!);
                }
            }

            namespace Altinn.App.Core.Internal.Instances
            {
                using Altinn.Platform.Storage.Interface.Models;

                public interface IInstanceClient
                {
                    Task<Instance> UpdateDataValues(Instance instance, Dictionary<string, string?> dataValues);
                }
            }

            {{(v9 ? v9Hooks : v8Hooks)}}
            """;
    }

    public static readonly (string, string) Package = (
        "Dibk.Ftpb.Common.AltinnApps",
        """
        using System;
        using System.Linq;
        using System.Threading.Tasks;
        using Altinn.App.Core.Features;
        using Altinn.Platform.Storage.Interface.Models;
        using Microsoft.Extensions.DependencyInjection;

        [assembly: System.Reflection.AssemblyVersion("0.0.1.0")]

        namespace Dibk.Ftpb.Common.AltinnApps
        {
            public class ProcessTaskEnd : IProcessTaskEnd
            {
                public Task End(string taskId, Instance instance) =>
                    taskId == "Task_1" && !instance.Data.Any(d => d.DataType == "Signatur")
                        ? throw new InvalidOperationException("Instance is missing required data element of type 'Signatur'.")
                        : Task.CompletedTask;
            }

            /// A package base class whose End the app's subclass inherits, as the Arbeidstilsynet package has.
            public abstract class PreSubmitDataModelProcessor : IProcessTaskEnd
            {
                public Task End(string taskId, Instance instance) => ProcessDataModel(instance);

                protected abstract Task ProcessDataModel(Instance instance);
            }

            public static class DibkCommonAltinnAppServices
            {
                public static IServiceCollection AddDibkCommonAltinnAppServices(this IServiceCollection services) =>
                    services.AddTransient<IProcessTaskEnd, ProcessTaskEnd>();
            }
        }
        """
    );
    public static readonly Lazy<CSharpProject> SourceProject = new(() =>
        TestProject.Referencing(("Altinn.App.Core", Source(false)))
    );
    public static readonly Lazy<CSharpProject> Target = new(() =>
        TestProject.Referencing(("Altinn.App.Core", Source(true)))
    );

    public static async Task<HookResult> ConvertHooks(TestApp app, params (string, string)[] packages)
    {
        var project =
            packages.Length == 0
                ? SourceProject.Value
                : TestProject.Referencing([("Altinn.App.Core", Source(false)), .. packages]);
        return new(
            await UpgradeRun.Of(UpgradeRun.Snapshot(app).WithAnalysis(V8Code.Analysis, project), new ProcessHooks())
        );
    }

    public static Advice Warning(string text) => new(text, "WARN");

    public static Advice Todo(string text) => new(text, "TODO");

    public static Advice Info(string text) => new(text, "INFO");

    /// <summary>The port's warning for a class that now implements <paramref name="v9Interface"/>.</summary>
    public static Advice Ported(string location, string type, string v9Interface) =>
        Warning($"{location}: {type} now implements {v9Interface}. " + RetryWarning);

    public const string RetryWarning =
        "A retry runs the whole hook again. All handlers in the step share the same StepId. "
        + "Build each outbound call's idempotency key from StepId and a stable name unique across handlers.";

    /// <summary>The line <paramref name="text"/> first occurs on in <paramref name="source"/>.</summary>
    public static int LineOf(string source, string text)
    {
        var index = source.IndexOf(text, StringComparison.Ordinal);
        return index < 0
            ? throw new ArgumentException($"Not in the fixture: {text}", nameof(text))
            : source[..index].Count(static c => c == '\n') + 1;
    }

    // The fixtures' usings are in order with the System namespaces first, so the upgrade puts the one it adds among them.
    public static string WithProcessImport(string source)
    {
        const string process = "Altinn.App.Core.Features.Process";
        var lines = source.Split('\n').ToList();
        var plain = lines
            .Select((line, index) => (line, index))
            .Where(l =>
                l.line.StartsWith("using ", StringComparison.Ordinal)
                && !l.line.StartsWith("using static ", StringComparison.Ordinal)
                && !l.line.Contains('=')
            )
            .ToList();
        var next = plain.FirstOrDefault(l =>
            !l.line.StartsWith("using System", StringComparison.Ordinal)
            && StringComparer.Ordinal.Compare(l.line[6..^1], process) > 0
        );
        var at = next.line is not null ? next.index : plain[^1].index + 1;
        lines.Insert(at, $"using {process};");
        return string.Join('\n', lines);
    }

    public static string InHandlerFile(string members) => HookExamples.WithProcessImport(InApp(members));

    /// <summary>A class in the app's namespace, after <see cref="Usings"/>.</summary>
    public static string InApp(string members) =>
        $$"""
            {{Usings}}

            namespace App.Logic;

            {{members}}
            """;

    /// <summary>
    /// The app's <c>Program</c>, registering services in <c>RegisterCustomAppServices</c>, one statement per
    /// registration.
    /// </summary>
    public static string Program(params string[] registrations) =>
        """
            using Altinn.App.Core.Features;
            using App.Logic;
            using Microsoft.Extensions.DependencyInjection;

            namespace App;

            public static class Program
            {
                public static void RegisterCustomAppServices(IServiceCollection services)
                {

            """
        + string.Concat(registrations.Select(static registration => $"        {registration}\n"))
        + """
                }
            }

            """;
}
