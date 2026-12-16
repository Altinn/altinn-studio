using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade;

public sealed class DataProcessingTests
{
    private const string Rules = "App/ui/form/RuleConfiguration.json";
    private const string Handler = "App/ui/form/RuleHandler.js";
    private const string Page = "App/ui/form/layouts/Page.json";
    private const string CalcFile = "App/models/model.calculation.json";
    private const string SchemaFile = "App/models/model.schema.json";
    private const string ProcessorFile = "App/logic/ConvertedLegacyRules/FormDataProcessor.cs";

    private const string DefaultModel = """
        namespace TestModels
        {
            public class Root
            {
                public decimal? a { get; set; }
                public decimal? b { get; set; }
                public decimal? total { get; set; }
                public string? text { get; set; }
                public string? selection { get; set; }
                public bool? complete { get; set; }
                public System.Collections.Generic.List<Row>? rows { get; set; }
            }

            public class Row
            {
                public decimal? x { get; set; }
                public decimal? y { get; set; }
                public decimal? sum { get; set; }
            }
        }
        """;

    private const string DefaultProgram = """
        using Altinn.App.Core.Features;
        using Microsoft.Extensions.DependencyInjection;

        public static class Program
        {
            public static void RegisterCustomAppServices(IServiceCollection services)
            {
                services.AddTransient<IDataProcessor, ExistingProcessor>();
            }
        }

        public class ExistingProcessor : IDataProcessor
        {
            public System.Threading.Tasks.Task ProcessDataRead(Altinn.Platform.Storage.Interface.Models.Instance instance, System.Guid? dataId, object data, string? language) => System.Threading.Tasks.Task.CompletedTask;
            public System.Threading.Tasks.Task ProcessDataWrite(Altinn.Platform.Storage.Interface.Models.Instance instance, System.Guid? dataId, object data, object? previousData, string? language) => System.Threading.Tasks.Task.CompletedTask;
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

    private static AppSnapshot Snapshot(TestApp app, bool compiled = false) =>
        UpgradeRun.Snapshot(app).Given(V8Code.Analysis, compiled ? _appProject.Value : null);

    private static TestApp BaseApp(
        string ruleConnectionJson,
        string handlerJs,
        string? pageJson = null,
        string? schemaJson = null,
        string? modelCode = null,
        string? programCode = DefaultProgram
    )
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","appLogic":{"classRef":"TestModels.Root"}}]}""")
            .WithFile("App/models/Root.cs", modelCode ?? DefaultModel)
            .WithFile(Rules, "{\"data\":{\"ruleConnection\":" + ruleConnectionJson + "}}")
            .WithFile(Handler, handlerJs);
        if (programCode is not null)
            app = app.WithFile(AppPaths.Program, programCode);
        if (pageJson is not null)
            app = app.WithFile(Page, pageJson);
        if (schemaJson is not null)
            app = app.WithFile(SchemaFile, schemaJson);
        return app;
    }

    private static ValueList<V9Calculation> ReadCalculations(UpgradeRun run, string path = CalcFile)
    {
        Assert.True(
            FormsCalculationsDocument.TryParse(TextContent.From(run.Text(path)).Encode(), out var document, out _)
        );
        var parser = new V9CalculationsParser(document);
        Assert.True(parser.TryParseList(out _));
        var result = new List<V9Calculation>();
        foreach (var entry in document.Calculations)
        {
            Assert.True(parser.TryParse(entry, out var calc, out _));
            result.Add(calc);
        }
        return [.. result];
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AQualifiedPropertyUsesTheNamedNamespaceForTheCalculation(bool compiled)
    {
        var app = BaseApp(
            """{"r":{"selectedFunction":"isLocal","inputParams":{"v":"Address.Code"},"outParams":{"outParam0":"IsLocal"}}}""",
            "var ruleHandlerObject = { isLocal: function(obj) { return obj.v === 'NO'; } };",
            modelCode: """
            namespace TestModels {
                public class Root { public bool IsLocal {get;set;} public Shared.Address Address {get;set;} }
                public class Address { public int Code {get;set;} }
            }
            namespace Shared { public class Address { public string Code {get;set;} } }
            """
        );

        var run = await UpgradeRun.Of(Snapshot(app, compiled), new DataProcessing());

        Assert.Contains("""return model.Address?.Code == "NO";""", run.Text(ProcessorFile), StringComparison.Ordinal);
        CompilesInUpgradedApp(run, "App/models/Root.cs", ProcessorFile, AppPaths.Program);
    }

    private static TestApp Decision(string declarations, string type) =>
        BaseApp(
            """{"r":{"selectedFunction":"decide","inputParams":{"v":"Amount"},"outParams":{"outParam0":"Decision"}}}""",
            "var ruleHandlerObject = { decide: function(obj) { return obj.v > 0 ? 1 : 0; } };",
            modelCode: $$"""
            namespace TestModels {
                {{declarations}}
                public class Root { public int Amount {get;set;} public {{type}} Decision {get;set;} }
            }
            """
        );

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AProcessorReturnsTheNonNullableEnumOfTheProperty(bool compiled)
    {
        var app = Decision("public enum Status { No, Yes }", "Status");

        var run = await UpgradeRun.Of(Snapshot(app, compiled), new DataProcessing());

        Assert.Contains("private static Status Decision(", run.Text(ProcessorFile), StringComparison.Ordinal);
        CompilesInUpgradedApp(run, "App/models/Root.cs", ProcessorFile, AppPaths.Program);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAliasForDecimalGivesANumericCalculation(bool compiled)
    {
        var app = Decision("using Money = System.Decimal;", "Money");

        var run = await UpgradeRun.Of(Snapshot(app, compiled), new DataProcessing());

        Assert.Equal("Decision", Assert.Single(ReadCalculations(run)).Field);
        Assert.Null(run.Result.Find(AppPath.Parse(ProcessorFile)));
    }

    [Theory]
    [InlineData("", "External.Status")]
    [InlineData("using Choice = External.Status;", "Choice")]
    public async Task AnUnknownOutputTypeLeavesTheRuleForManualConversion(string declarations, string type)
    {
        var app = Decision(declarations, type);

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Manual, run.Step("layouts.calculations").Status);
        Assert.Null(run.Result.Find(AppPath.Parse(ProcessorFile)));
        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
        Assert.True(
            FormsRuleConfigurationDocument.TryParse(TextContent.From(run.Text(Rules)).Encode(), out var rules, out _)
        );
        Assert.Equal(["r"], rules.DataProcessing.Select(r => r.Id));
    }

    [Fact]
    public async Task ConvertsSimpleSumRuleToCalculationAndRemovesItFromRuleConfiguration()
    {
        var app = BaseApp(
            """
            {
              "sum": {
                "selectedFunction": "sum",
                "inputParams": { "a": "a", "b": "b" },
                "outParams": { "outParam0": "total" }
              }
            }
            """,
            "var ruleHandlerObject = { sum: function(obj) { return (obj.a ? +obj.a : 0) + (obj.b ? +obj.b : 0); } };"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        var step = run.Step("layouts.calculations");
        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal("layouts.expressionConversions", finding.Code);

        var calc = Assert.Single(ReadCalculations(run));
        Assert.Equal("total", calc.Field);
        Assert.Equal(
            new FormsExpression.FunctionCall(
                "plus",
                [
                    new FormsExpression.FunctionCall(
                        "dataModel",
                        [new FormsExpression.Text("a"), new FormsExpression.Text("model")]
                    ),
                    new FormsExpression.FunctionCall(
                        "dataModel",
                        [new FormsExpression.Text("b"), new FormsExpression.Text("model")]
                    ),
                ]
            ),
            calc.Expression
        );

        Assert.True(
            FormsRuleConfigurationDocument.TryParse(TextContent.From(run.Text(Rules)).Encode(), out var rules, out _)
        );
        Assert.Empty(rules.DataProcessing);
    }

    [Fact]
    public async Task NullableCalculationUpdatesSchemaToAllowNull()
    {
        var app = BaseApp(
            """
            {
              "nullable": {
                "selectedFunction": "maybe",
                "inputParams": { "a": "a" },
                "outParams": { "outParam0": "total" }
              }
            }
            """,
            "var ruleHandlerObject = { maybe: function(obj) { if (obj.a == null) return null; return obj.a + 1; } };",
            schemaJson: """{"properties":{"a":{"type":"number"},"total":{"type":"number"}}}"""
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        Assert.True(
            FormsDataModelSchemaDocument.TryParse(
                TextContent.From(run.Text(SchemaFile)).Encode(),
                out var schema,
                out _
            )
        );
        Assert.Contains("""["number", "null"]""", schema.Content.Value, StringComparison.Ordinal);
        Assert.Single(ReadCalculations(run));
    }

    [Fact]
    public async Task RepeatingRowDuplicatesCollapseIntoOneRepeatingCalculation()
    {
        var app = BaseApp(
            """
            {
              "r0": {
                "selectedFunction": "sum",
                "inputParams": { "x": "rows[0].x", "y": "rows[0].y" },
                "outParams": { "outParam0": "rows[0].sum" }
              },
              "r1": {
                "selectedFunction": "sum",
                "inputParams": { "x": "rows[1].x", "y": "rows[1].y" },
                "outParams": { "outParam0": "rows[1].sum" }
              }
            }
            """,
            "var ruleHandlerObject = { sum: function(obj) { return (obj.x ? +obj.x : 0) + (obj.y ? +obj.y : 0); } };"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        var calc = Assert.Single(ReadCalculations(run));
        Assert.Equal("rows.sum", calc.Field);
        Assert.Equal(
            new FormsExpression.FunctionCall(
                "plus",
                [
                    new FormsExpression.FunctionCall(
                        "dataModel",
                        [new FormsExpression.Text("rows.x"), new FormsExpression.Text("model")]
                    ),
                    new FormsExpression.FunctionCall(
                        "dataModel",
                        [new FormsExpression.Text("rows.y"), new FormsExpression.Text("model")]
                    ),
                ]
            ),
            calc.Expression
        );
    }

    [Fact]
    public async Task ConvertsFiniteCheckboxSelectionSumUsingOptionFile()
    {
        var app = BaseApp(
                """
                {
                  "calc": {
                    "selectedFunction": "sumSelected",
                    "inputParams": { "checkbox": "selection", "val0": "a", "val1": "b" },
                    "outParams": { "outParam0": "total" }
                  }
                }
                """,
                """
                var ruleHandlerObject = {
                  sumSelected: function(obj) {
                    if (obj.checkbox == null) return 0;
                    let sum = 0;
                    obj.checkbox.split(',').forEach(id => {
                      const key = `val${id}`;
                      sum += obj[key] ? +obj[key] : 0;
                    });
                    return sum;
                  }
                };
                """,
                pageJson: """{"data":{"layout":[{"id":"choices","type":"Checkboxes","dataModelBindings":{"simpleBinding":"selection"},"optionsId":"choices"}]}}"""
            )
            .WithFile("App/options/choices.json", """[{"value":"0"},{"value":"1"}]""");

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        var calc = Assert.Single(ReadCalculations(run));
        Assert.Equal("total", calc.Field);
        Assert.Contains("commaContains", run.Text(CalcFile), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConflictingExistingCalculationLeavesRuleAndReportsManualConflict()
    {
        var app = BaseApp(
                """
                {
                  "sum": {
                    "selectedFunction": "sum",
                    "inputParams": { "a": "a", "b": "b" },
                    "outParams": { "outParam0": "total" }
                  }
                }
                """,
                "var ruleHandlerObject = { sum: function(obj) { return (obj.a ? +obj.a : 0) + (obj.b ? +obj.b : 0); } };"
            )
            .WithFile(CalcFile, """{"calculations":[{"field":"total","expression":42}]}""");

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        var step = run.Step("layouts.calculations");
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Contains(step.Findings, finding => finding.Code == "layouts.expressionConflicts");
        Assert.Null(run.Result.Find(AppPath.Parse(ProcessorFile)));
        Assert.True(
            FormsRuleConfigurationDocument.TryParse(TextContent.From(run.Text(Rules)).Encode(), out var rules, out _)
        );
        Assert.Single(rules.DataProcessing);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConnectedRulesBecomeACompilingGeneratedDataProcessorRegisteredBeforeAppProcessors(bool compiled)
    {
        var app = BaseApp(
            """
            {
              "first": {
                "selectedFunction": "step",
                "inputParams": { "a": "a" },
                "outParams": { "outParam0": "b" }
              },
              "second": {
                "selectedFunction": "roundSum",
                "inputParams": { "a": "b" },
                "outParams": { "outParam0": "total" }
              }
            }
            """,
            """
            var ruleHandlerObject = {
              step: function(obj) { return (obj.a ? +obj.a : 0) + 1; },
              roundSum: function(obj) { return Math.round((obj.a ? +obj.a : 0) * 1.5); }
            };
            """
        );

        var run = await UpgradeRun.Of(Snapshot(app, compiled), new DataProcessing());

        var step = run.Step("layouts.calculations");
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Contains(step.Findings, f => f.Code == "layouts.processorCreated" && f.Kind == FindingKind.Changed);
        Assert.Contains(step.Findings, f => f.Code == "layouts.processorsRegistered" && f.Kind == FindingKind.Changed);
        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));

        var processorCode = run.Text(ProcessorFile);
        Assert.Contains("public class FormDataProcessor", processorCode, StringComparison.Ordinal);
        Assert.Contains("Math.Round(", processorCode, StringComparison.Ordinal);

        var programCode = run.Text(AppPaths.Program);
        Assert.Contains("using Altinn.App.Logic.ConvertedLegacyRules;", programCode, StringComparison.Ordinal);
        Assert.Contains(
            "ServiceDescriptor.Transient<IDataProcessor, FormDataProcessor>()",
            programCode,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "ServiceDescriptor.Transient<IDataWriteProcessor, FormDataProcessor>()",
            programCode,
            StringComparison.Ordinal
        );

        Assert.True(
            FormsRuleConfigurationDocument.TryParse(TextContent.From(run.Text(Rules)).Encode(), out var rules, out _)
        );
        Assert.Empty(rules.DataProcessing);

        CompilesInUpgradedApp(run, "App/models/Root.cs", ProcessorFile, AppPaths.Program);
    }

    [Fact]
    public async Task MixedRulesWriteExpressionsAndProcessorAndLeaveUnsupportedRuleForManualWork()
    {
        var app = BaseApp(
            """
            {
              "expr": {
                "selectedFunction": "sum",
                "inputParams": { "a": "a", "b": "b" },
                "outParams": { "outParam0": "total" }
              },
              "csharp": {
                "selectedFunction": "rounded",
                "inputParams": { "a": "a" },
                "outParams": { "outParam0": "text" }
              },
              "manual": {
                "selectedFunction": "unsupported",
                "inputParams": { "a": "a" },
                "outParams": { "outParam0": "selection" }
              }
            }
            """,
            """
            var ruleHandlerObject = {
              sum: function(obj) { return (obj.a ? +obj.a : 0) + (obj.b ? +obj.b : 0); },
              rounded: function(obj) { return Math.round(obj.a ? +obj.a : 0).toString(); },
              unsupported: function(obj) { const h = x => x; return h(obj.a).toString(); }
            };
            """
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        var step = run.Step("layouts.calculations");
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Single(ReadCalculations(run));
        Assert.NotNull(run.Result.Find(AppPath.Parse(ProcessorFile)));
        Assert.DoesNotContain("TODO: Manual conversion required", run.Text(ProcessorFile), StringComparison.Ordinal);

        var manualFinding = Assert.Single(step.Findings, f => f.Kind == FindingKind.Manual);
        Assert.Equal("layouts.processorRules", manualFinding.Code);
        Assert.Contains("manual", manualFinding.Message, StringComparison.Ordinal);
        Assert.Contains("unsupported", manualFinding.Message, StringComparison.Ordinal);

        // Converted rules removed; only the unconvertible rule stays in RuleConfiguration.json.
        Assert.True(
            FormsRuleConfigurationDocument.TryParse(TextContent.From(run.Text(Rules)).Encode(), out var rules, out _)
        );
        Assert.Equal(["manual"], rules.DataProcessing.Select(r => r.Id));

        CompilesInUpgradedApp(run, "App/models/Root.cs", ProcessorFile, AppPaths.Program);
    }

    [Fact]
    public async Task WhenAllPendingRulesFailCSharpConversionNoProcessorFileIsCreated()
    {
        var app = BaseApp(
            """
            {
              "bad": {
                "selectedFunction": "unsupported",
                "inputParams": { "a": "a" },
                "outParams": { "outParam0": "total" }
              }
            }
            """,
            "var ruleHandlerObject = { unsupported: function(obj) { return new Date().getFullYear(); } };"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Manual, run.Step("layouts.calculations").Status);
        Assert.Null(run.Result.Find(AppPath.Parse(ProcessorFile)));
        Assert.Equal(DefaultProgram, run.Text(AppPaths.Program));
        Assert.True(
            FormsRuleConfigurationDocument.TryParse(TextContent.From(run.Text(Rules)).Encode(), out var rules, out _)
        );
        Assert.Equal(["bad"], rules.DataProcessing.Select(r => r.Id));
    }

    [Fact]
    public async Task ExistingDifferentProcessorFileCausesConflictAndKeepsRules()
    {
        var app = BaseApp(
                """
                {
                  "rounded": {
                    "selectedFunction": "rounded",
                    "inputParams": { "a": "a" },
                    "outParams": { "outParam0": "total" }
                  }
                }
                """,
                "var ruleHandlerObject = { rounded: function(obj) { return Math.round(obj.a ? +obj.a : 0); } };"
            )
            .WithFile(ProcessorFile, "// hand-edited processor\n");

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Manual, run.Step("layouts.calculations").Status);
        Assert.Contains(run.Step("layouts.calculations").Findings, f => f.Code == "layouts.processorConflict");
        Assert.Equal("// hand-edited processor\n", run.Text(ProcessorFile));
        Assert.True(
            FormsRuleConfigurationDocument.TryParse(TextContent.From(run.Text(Rules)).Encode(), out var rules, out _)
        );
        Assert.Single(rules.DataProcessing);
    }

    [Fact]
    public async Task ExistingProcessorFileStillOwnsItsNameAgainstACollidingLayoutSet()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.LayoutSets,
                """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]},{"id":"Form","dataType":"model","tasks":["Task_2"]}]}"""
            )
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","appLogic":{"classRef":"TestModels.Root"}}]}""")
            .WithFile("App/models/Root.cs", DefaultModel)
            .WithFile(AppPaths.Program, DefaultProgram)
            .WithFile(ProcessorFile, "// owned by 'form'\n")
            .WithFile(
                "App/ui/Form/RuleConfiguration.json",
                """{"data":{"ruleConnection":{"r":{"selectedFunction":"rounded","inputParams":{"a":"a"},"outParams":{"outParam0":"total"}}}}}"""
            )
            .WithFile(
                "App/ui/Form/RuleHandler.js",
                "var ruleHandlerObject = { rounded: function(obj) { return Math.round(obj.a ? +obj.a : 0); } };"
            );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Manual, run.Step("layouts.calculations").Status);
        Assert.Contains(run.Step("layouts.calculations").Findings, f => f.Code == "layouts.processorCollision");
        Assert.Equal("// owned by 'form'\n", run.Text(ProcessorFile));
    }

    [Fact]
    public async Task MissingRegistrationMethodLeavesRegistrationManualAndStillCreatesProcessor()
    {
        var app = BaseApp(
            """
            {
              "rounded": {
                "selectedFunction": "rounded",
                "inputParams": { "a": "a" },
                "outParams": { "outParam0": "total" }
              }
            }
            """,
            "var ruleHandlerObject = { rounded: function(obj) { return Math.round(obj.a ? +obj.a : 0); } };",
            programCode: "Console.WriteLine();\n"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        var step = run.Step("layouts.calculations");
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Contains(step.Findings, f => f.Code == "layouts.processorCreated");
        Assert.Contains(step.Findings, f => f.Code == "layouts.processorRegistration" && f.Kind == FindingKind.Manual);
        Assert.NotNull(run.Result.Find(AppPath.Parse(ProcessorFile)));
        Assert.True(
            FormsRuleConfigurationDocument.TryParse(TextContent.From(run.Text(Rules)).Encode(), out var rules, out _)
        );
        Assert.Empty(rules.DataProcessing);
    }

    [Fact]
    public async Task ShadowedGeneratedClassNameIsQualifiedInProgramCs()
    {
        var app = BaseApp(
            """
            {
              "rounded": {
                "selectedFunction": "rounded",
                "inputParams": { "a": "a" },
                "outParams": { "outParam0": "total" }
              }
            }
            """,
            "var ruleHandlerObject = { rounded: function(obj) { return Math.round(obj.a ? +obj.a : 0); } };",
            programCode: """
            using Altinn.App.Core.Features;
            using Microsoft.Extensions.DependencyInjection;

            public static class Program
            {
                public static void RegisterCustomAppServices(IServiceCollection services)
                {
                    services.AddTransient<IDataProcessor, MyApp.FormDataProcessor>();
                }
            }

            namespace MyApp
            {
                public class FormDataProcessor : IDataProcessor
                {
                    public System.Threading.Tasks.Task ProcessDataRead(Altinn.Platform.Storage.Interface.Models.Instance instance, System.Guid? dataId, object data, string? language) => System.Threading.Tasks.Task.CompletedTask;
                    public System.Threading.Tasks.Task ProcessDataWrite(Altinn.Platform.Storage.Interface.Models.Instance instance, System.Guid? dataId, object data, object? previousData, string? language) => System.Threading.Tasks.Task.CompletedTask;
                }
            }
            """
        );

        var run = await UpgradeRun.Of(Snapshot(app, compiled: true), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        Assert.Contains(
            "global::Altinn.App.Logic.ConvertedLegacyRules.FormDataProcessor",
            run.Text(AppPaths.Program),
            StringComparison.Ordinal
        );
        CompilesInUpgradedApp(run, "App/models/Root.cs", ProcessorFile, AppPaths.Program);
    }

    [Fact]
    public async Task UnreadableDataProcessingRuleIsReportedByRuleConfigurationsCheckAndLeftUntouched()
    {
        var app = BaseApp(
            """
            {
              "bad": { "selectedFunction": 42 },
              "good": {
                "selectedFunction": "sum",
                "inputParams": { "a": "a", "b": "b" },
                "outParams": { "outParam0": "total" }
              }
            }
            """,
            "var ruleHandlerObject = { sum: function(obj) { return (obj.a ? +obj.a : 0) + (obj.b ? +obj.b : 0); } };"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new RuleConfigurations(), new DataProcessing());

        var check = Assert.Single(run.Step("layouts.ruleConfigurations").Findings);
        Assert.Equal("file.unreadablePart", check.Code);
        Assert.Contains("/data/ruleConnection/bad/selectedFunction", check.Message, StringComparison.Ordinal);

        Assert.True(
            FormsRuleConfigurationDocument.TryParse(TextContent.From(run.Text(Rules)).Encode(), out var rules, out _)
        );
        Assert.Equal(["bad"], rules.DataProcessing.Select(r => r.Id));
        Assert.Single(ReadCalculations(run));
    }
}
