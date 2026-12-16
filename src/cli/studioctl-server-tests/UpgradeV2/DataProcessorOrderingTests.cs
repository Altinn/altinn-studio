using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Studioctl.Tests.UpgradeV2;

/// <summary>
/// Ordering and replacement of generated data processor registrations in <c>App/Program.cs</c>. Generated processors
/// run before the app's own processors (via <c>try { ... } finally { services.Insert(...); }</c>), existing generated
/// registrations are replaced without duplicates, and registrations never redirect outside <c>App/Program.cs</c>.
/// </summary>
public sealed class DataProcessorOrderingTests
{
    private const string Rules = "App/ui/form/RuleConfiguration.json";
    private const string Handler = "App/ui/form/RuleHandler.js";
    private const string ProcessorFile = "App/logic/ConvertedLegacyRules/FormDataProcessor.cs";
    private const string RoundedRule =
        """{"data":{"ruleConnection":{"r":{"selectedFunction":"rounded","inputParams":{"a":"a"},"outParams":{"outParam0":"total"}}}}}""";
    private const string RoundedHandler =
        "var ruleHandlerObject = { rounded: function(obj) { return Math.round(obj.a ? +obj.a : 0); } };";

    private const string DefaultModel = """
        namespace TestModels
        {
            public class Root
            {
                public decimal? a { get; set; }
                public decimal? b { get; set; }
                public decimal? total { get; set; }
                public string? text { get; set; }
            }
        }
        """;

    private const string AppCoreStub = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;

        namespace Altinn.Platform.Storage.Interface.Models
        {
            public class Instance { }
        }

        namespace Altinn.App.Core.Models
        {
            public enum ChangeType { Updated, Created, Deleted }
            public interface IInstanceDataMutator { }
            public record FormDataChange(ChangeType Type, object CurrentFormData);
            public record DataElementChanges(IEnumerable<FormDataChange> FormDataChanges);
        }

        namespace Altinn.App.Core.Features
        {
            public interface IDataProcessor
            {
                Task ProcessDataRead(Altinn.Platform.Storage.Interface.Models.Instance instance, Guid? dataId, object data, string? language);
                Task ProcessDataWrite(Altinn.Platform.Storage.Interface.Models.Instance instance, Guid? dataId, object data, object? previousData, string? language);
            }

            public interface IDataWriteProcessor
            {
                Task ProcessDataWrite(Altinn.App.Core.Models.IInstanceDataMutator mutator, string taskId, Altinn.App.Core.Models.DataElementChanges changes, string? language);
            }
        }
        """;

    private static readonly Lazy<CSharpProject> _appProject = new(() =>
        TestProject.Referencing(("Altinn.App.Core", AppCoreStub))
    );

    [Theory]
    [InlineData("AddTransient<IDataProcessor, Existing>")]
    [InlineData("AddScoped<IDataProcessor, Existing>")]
    [InlineData("AddSingleton<Altinn.App.Core.Features.IDataProcessor, Existing>")]
    [InlineData("AddTransient<IDataProcessor>", "_ => new Existing()")]
    [InlineData("AddTransient<IDataWriteProcessor, Existing>")]
    [InlineData("AddTransient", "typeof(IDataProcessor), typeof(Existing)")]
    [InlineData("AddAppProcessors")]
    public async Task MigratedCalculationsRunBeforeExistingProcessors(string registration, string arguments = "")
    {
        var original = OrderingProgram(
            $$"""
            services.AddTransient<IUnrelated, Unrelated>();
            // Keep the application's processors in their original order.
            services.{{registration}}({{arguments}});
            services.AddTransient<IDataProcessor, Second>();
            """
        );
        var app = App(original);

        foreach (var compiled in new[] { false, true })
        {
            var run = await UpgradeRun.Of(Snapshot(app, compiled), new DataProcessing());

            Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
            var updated = run.Text(AppPaths.Program);
            Assert.Contains("// Keep the application's processors in their original order.", updated);

            var (tryBody, finallyBody) = SplitTryFinally(updated);
            var unrelatedPos = tryBody.IndexOf("AddTransient<IUnrelated, Unrelated>()", StringComparison.Ordinal);
            var firstPos = tryBody.IndexOf($"services.{registration}({arguments});", StringComparison.Ordinal);
            var secondPos = tryBody.IndexOf("AddTransient<IDataProcessor, Second>()", StringComparison.Ordinal);
            Assert.True(unrelatedPos >= 0 && firstPos > unrelatedPos && secondPos > firstPos, tryBody);

            Assert.Equal(
                [
                    "services.Insert(0, global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Transient<IDataProcessor, FormDataProcessor>());",
                    "services.Insert(1, global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Transient<IDataWriteProcessor, FormDataProcessor>());",
                ],
                finallyBody
            );

            CompilesInUpgradedApp(run, "App/models/Root.cs", ProcessorFile, AppPaths.Program);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ConditionalRegistrationsAndEarlyReturnsStayIntactBeforeInsertion(
        bool throughHelper,
        bool returnEarly
    )
    {
        var program = OrderingProgram(
            $$"""
            {{(
                throughHelper
                    ? "services.AddAppProcessors();"
                    : "services.TryAddTransient<IDataProcessor, Existing>(); services.TryAddTransient<IDataWriteProcessor, Existing>();"
            )}}
            if ({{returnEarly.ToString().ToLowerInvariant()}}) return;
            services.AddTransient<IDataProcessor, Second>();
            """
        );

        var run = await UpgradeRun.Of(Snapshot(App(program)), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        var updated = run.Text(AppPaths.Program);
        var (tryBody, finallyBody) = SplitTryFinally(updated);
        if (throughHelper)
            Assert.Contains("services.AddAppProcessors();", tryBody, StringComparison.Ordinal);
        else
        {
            Assert.Contains("services.TryAddTransient<IDataProcessor, Existing>();", tryBody, StringComparison.Ordinal);
            Assert.Contains(
                "services.TryAddTransient<IDataWriteProcessor, Existing>();",
                tryBody,
                StringComparison.Ordinal
            );
        }
        Assert.Contains($"if ({returnEarly.ToString().ToLowerInvariant()})", tryBody, StringComparison.Ordinal);
        Assert.Contains("services.AddTransient<IDataProcessor, Second>();", tryBody, StringComparison.Ordinal);
        Assert.Equal(
            [
                "services.Insert(0, global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Transient<IDataProcessor, FormDataProcessor>());",
                "services.Insert(1, global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Transient<IDataWriteProcessor, FormDataProcessor>());",
            ],
            finallyBody
        );
        CompilesInUpgradedApp(run, "App/models/Root.cs", ProcessorFile, AppPaths.Program);
    }

    [Theory]
    [InlineData("MyApp.FormDataProcessor")]
    [InlineData("global::MyApp.FormDataProcessor")]
    public async Task QualifiedAppProcessorWithGeneratedShortNameIsPreserved(string appProcessor)
    {
        var program = $$"""
            using Altinn.App.Core.Features;
            using Microsoft.Extensions.DependencyInjection;

            public static class Program
            {
                public static void RegisterCustomAppServices(IServiceCollection services)
                {
                    services.AddTransient<IDataProcessor, {{appProcessor}}>();
                }
            }
            """;

        var run = await UpgradeRun.Of(Snapshot(App(program)), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        var updated = run.Text(AppPaths.Program);
        var (tryBody, finallyBody) = SplitTryFinally(updated);
        Assert.Contains($"services.AddTransient<IDataProcessor, {appProcessor}>();", tryBody, StringComparison.Ordinal);
        Assert.Equal(
            [
                "services.Insert(0, global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Transient<IDataProcessor, FormDataProcessor>());",
                "services.Insert(1, global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Transient<IDataWriteProcessor, FormDataProcessor>());",
            ],
            finallyBody
        );
    }

    [Fact]
    public async Task MultipleGeneratedProcessorsAreRegisteredOnceAcrossRepeatedUpgrades()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.LayoutSets,
                """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]},{"id":"other","dataType":"model","tasks":["Task_2"]}]}"""
            )
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","appLogic":{"classRef":"TestModels.Root"}}]}""")
            .WithFile("App/models/Root.cs", DefaultModel)
            .WithFile(AppPaths.Program, OrderingProgram("services.AddAppProcessors();"))
            .WithFile(Rules, RoundedRule)
            .WithFile(Handler, RoundedHandler)
            .WithFile(
                "App/ui/other/RuleConfiguration.json",
                """{"data":{"ruleConnection":{"r2":{"selectedFunction":"rounded","inputParams":{"b":"b"},"outParams":{"outParam0":"text"}}}}}"""
            )
            .WithFile(
                "App/ui/other/RuleHandler.js",
                "var ruleHandlerObject = { rounded: function(obj) { return Math.round(obj.b ? +obj.b : 0).toString(); } };"
            );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        var otherFile = "App/logic/ConvertedLegacyRules/OtherDataProcessor.cs";
        Assert.NotNull(run.Result.Find(AppPath.Parse(ProcessorFile)));
        Assert.NotNull(run.Result.Find(AppPath.Parse(otherFile)));

        var updated = run.Text(AppPaths.Program);
        var (tryBody, finallyBody) = SplitTryFinally(updated);
        Assert.Contains("services.AddAppProcessors();", tryBody, StringComparison.Ordinal);
        // FormDataProcessor is inserted at 0,1 first, then OtherDataProcessor at 0,1, so both run before Existing.
        Assert.Equal(
            [
                "services.Insert(0, global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Transient<IDataProcessor, FormDataProcessor>());",
                "services.Insert(1, global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Transient<IDataWriteProcessor, FormDataProcessor>());",
                "services.Insert(0, global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Transient<IDataProcessor, OtherDataProcessor>());",
                "services.Insert(1, global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Transient<IDataWriteProcessor, OtherDataProcessor>());",
            ],
            finallyBody
        );
        CompilesInUpgradedApp(run, "App/models/Root.cs", ProcessorFile, otherFile, AppPaths.Program);

        // Re-running with only OtherDataProcessor pending keeps the already-registered Program.cs unchanged.
        var rerunApp = app.WithFile(AppPaths.Program, updated)
            .WithFile(Rules, """{"data":{"ruleConnection":{}}}""")
            .WithFile(ProcessorFile, run.Text(ProcessorFile))
            .WithFile(otherFile, run.Text(otherFile));
        var rerun = await UpgradeRun.Of(Snapshot(rerunApp), new DataProcessing());
        Assert.Equal(updated, rerun.Text(AppPaths.Program));
        Assert.DoesNotContain(
            rerun.Step("layouts.calculations").Findings,
            f => f.Code == "layouts.processorsRegistered"
        );
    }

    [Theory]
    [InlineData(
        "services.AddTransient<IDataProcessor, Existing>().AddTransient<IDataWriteProcessor, FormDataProcessor>();"
    )]
    [InlineData(
        "services.AddTransient<IDataWriteProcessor, FormDataProcessor>().AddTransient<IDataProcessor, Existing>();"
    )]
    [InlineData(
        "services.AddTransient<IDataProcessor, FormDataProcessor>().AddTransient<IDataProcessor, Existing>().AddTransient<IDataWriteProcessor, FormDataProcessor>();"
    )]
    public async Task ChainedGeneratedRegistrationsPreserveAppProcessorsWithoutDuplicates(string registrations)
    {
        var program = OrderingProgram(registrations, includeGeneratedUsing: true);

        var run = await UpgradeRun.Of(Snapshot(App(program)), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        var updated = run.Text(AppPaths.Program);
        var (tryBody, finallyBody) = SplitTryFinally(updated);
        Assert.Contains("services.AddTransient<IDataProcessor, Existing>();", tryBody, StringComparison.Ordinal);
        Assert.DoesNotContain("FormDataProcessor", tryBody, StringComparison.Ordinal);
        Assert.Equal(
            [
                "services.Insert(0, global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Transient<IDataProcessor, FormDataProcessor>());",
                "services.Insert(1, global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Transient<IDataWriteProcessor, FormDataProcessor>());",
            ],
            finallyBody
        );
        CompilesInUpgradedApp(run, "App/models/Root.cs", ProcessorFile, AppPaths.Program);
    }

    [Theory]
    [InlineData("IDataWriteProcessor", "FormDataProcessor")]
    [InlineData("IDataProcessor", "FormDataProcessor")]
    [InlineData("IDataWriteProcessor", "Altinn.App.Logic.ConvertedLegacyRules.FormDataProcessor")]
    [InlineData("IDataProcessor", "Altinn.App.Logic.ConvertedLegacyRules.FormDataProcessor")]
    [InlineData("IDataWriteProcessor", "global::Altinn.App.Logic.ConvertedLegacyRules.FormDataProcessor")]
    [InlineData("IDataProcessor", "global::Altinn.App.Logic.ConvertedLegacyRules.FormDataProcessor")]
    public async Task ExistingGeneratedRegistrationIsMovedAndReplacedWithoutRunningTwice(
        string oldInterface,
        string oldClass
    )
    {
        var program = OrderingProgram(
            $$"""
            services.AddTransient<IDataProcessor, Existing>();
            services.AddTransient<{{oldInterface}}, {{oldClass}}>();
            """,
            includeGeneratedUsing: !oldClass.Contains('.', StringComparison.Ordinal)
        );

        var run = await UpgradeRun.Of(Snapshot(App(program)), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        var updated = run.Text(AppPaths.Program);
        Assert.Equal(1, updated.Split("IDataWriteProcessor, FormDataProcessor").Length - 1);
        Assert.Equal(1, updated.Split("IDataProcessor, FormDataProcessor").Length - 1);
        Assert.Equal(1, updated.Split("services.AddTransient<").Length - 1);
        Assert.True(
            updated.IndexOf("IDataProcessor, FormDataProcessor", StringComparison.Ordinal)
                > updated.IndexOf("IDataProcessor, Existing", StringComparison.Ordinal)
        );
        var (tryBody, finallyBody) = SplitTryFinally(updated);
        Assert.DoesNotContain("FormDataProcessor", tryBody, StringComparison.Ordinal);
        Assert.Equal(2, finallyBody.Length);
        CompilesInUpgradedApp(run, "App/models/Root.cs", ProcessorFile, AppPaths.Program);
    }

    [Fact]
    public async Task MissingAppEntryPointNeverRedirectsRegistrationToASiblingProgram()
    {
        const string sibling =
            "public static class Program { public static void RegisterCustomAppServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { } }\n";
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","appLogic":{"classRef":"TestModels.Root"}}]}""")
            .WithFile("App/models/Root.cs", DefaultModel)
            .WithFile(Rules, RoundedRule)
            .WithFile(Handler, RoundedHandler)
            .WithFile("Program.cs", sibling);

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        var step = run.Step("layouts.calculations");
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Contains(step.Findings, f => f.Code == "layouts.processorRegistration" && f.Kind == FindingKind.Manual);
        Assert.Equal(sibling, run.Text("Program.cs"));
    }

    private static TestApp App(string programCode) =>
        TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","appLogic":{"classRef":"TestModels.Root"}}]}""")
            .WithFile("App/models/Root.cs", DefaultModel)
            .WithFile(AppPaths.Program, programCode)
            .WithFile(Rules, RoundedRule)
            .WithFile(Handler, RoundedHandler);

    private static AppSnapshot Snapshot(TestApp app, bool compiled = false) =>
        UpgradeRun.Snapshot(app).Given(V8Project.Value, compiled ? _appProject.Value : null);

    private static (string TryBody, string[] FinallyStatements) SplitTryFinally(string programSource)
    {
        var root = CSharpSyntaxTree.ParseText(programSource).GetCompilationUnitRoot();
        var method = root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single(m => m.Identifier.ValueText == "RegisterCustomAppServices");
        var body = method.Body ?? throw new InvalidOperationException("Missing body.");
        var tryStatement = Assert.IsType<TryStatementSyntax>(Assert.Single(body.Statements));
        Assert.Empty(tryStatement.Catches);
        Assert.NotNull(tryStatement.Finally);
        var finallyStatements = tryStatement
            .Finally.Block.Statements.Select(s => s.NormalizeWhitespace().ToFullString())
            .ToArray();
        return (tryStatement.Block.NormalizeWhitespace().ToFullString(), finallyStatements);
    }

    private static void CompilesInUpgradedApp(UpgradeRun run, params string[] paths)
    {
        var compilation = UpgradedApp.Compile(
            _appProject.Value.WithoutCode,
            paths.Select(path =>
                CSharpSyntaxTree.ParseText(
                    run.Text(path),
                    CSharpDocument.WithoutProject,
                    path,
                    cancellationToken: TestContext.Current.CancellationToken
                )
            )
        );
        var errors = compilation
            .GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    private static string OrderingProgram(string registrations, bool includeGeneratedUsing = false) =>
        $$"""
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.DependencyInjection.Extensions;
            using Altinn.App.Core.Features;
            {{(includeGeneratedUsing ? "using Altinn.App.Logic.ConvertedLegacyRules;\n" : "")}}public static class Entry
            {
                public static void RegisterCustomAppServices(IServiceCollection services)
                {
                    {{registrations}}
                }
            }

            public static class Helpers
            {
                public static void AddAppProcessors(this IServiceCollection services)
                {
                    services.TryAddTransient<IDataProcessor, Existing>();
                    services.TryAddTransient<IDataWriteProcessor, Existing>();
                }
            }

            public interface IUnrelated { }
            public class Unrelated : IUnrelated { }
            public class Existing : IDataProcessor, IDataWriteProcessor
            {
                public System.Threading.Tasks.Task ProcessDataRead(Altinn.Platform.Storage.Interface.Models.Instance instance, System.Guid? dataId, object data, string? language) => System.Threading.Tasks.Task.CompletedTask;
                public System.Threading.Tasks.Task ProcessDataWrite(Altinn.Platform.Storage.Interface.Models.Instance instance, System.Guid? dataId, object data, object? previousData, string? language) => System.Threading.Tasks.Task.CompletedTask;
                public System.Threading.Tasks.Task ProcessDataWrite(Altinn.App.Core.Models.IInstanceDataMutator mutator, string taskId, Altinn.App.Core.Models.DataElementChanges changes, string? language) => System.Threading.Tasks.Task.CompletedTask;
            }
            public class Second : IDataProcessor
            {
                public System.Threading.Tasks.Task ProcessDataRead(Altinn.Platform.Storage.Interface.Models.Instance instance, System.Guid? dataId, object data, string? language) => System.Threading.Tasks.Task.CompletedTask;
                public System.Threading.Tasks.Task ProcessDataWrite(Altinn.Platform.Storage.Interface.Models.Instance instance, System.Guid? dataId, object data, object? previousData, string? language) => System.Threading.Tasks.Task.CompletedTask;
            }
            """;
}
