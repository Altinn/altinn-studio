using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class DataProcessingTests
{
    private const string Rules = "App/ui/form/RuleConfiguration.json";
    private const string Handler = "App/ui/form/RuleHandler.js";
    private const string Page = "App/ui/form/layouts/Page.json";
    private const string CalcFile = "App/models/model.calculation.json";
    private const string SchemaFile = "App/models/model.schema.json";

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

    private static AppSnapshot Snapshot(TestApp app) => UpgradeRun.Snapshot(app).Given(V8Project.Value, null);

    private static TestApp BaseApp(
        string ruleConnectionJson,
        string handlerJs,
        string? pageJson = null,
        string? schemaJson = null,
        string? modelCode = null
    )
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","appLogic":{"classRef":"TestModels.Root"}}]}""")
            .WithFile("App/models/Root.cs", modelCode ?? DefaultModel)
            .WithFile(Rules, "{\"data\":{\"ruleConnection\":" + ruleConnectionJson + "}}")
            .WithFile(Handler, handlerJs);
        if (pageJson is not null)
            app = app.WithFile(Page, pageJson);
        if (schemaJson is not null)
            app = app.WithFile(SchemaFile, schemaJson);
        return app;
    }

    private static ValueList<V9Calculation> ReadCalculations(UpgradeRun run, string path = CalcFile)
    {
        Assert.True(FormsCalculationsDocument.TryParse(TextContent.From(run.Text(path)), out var document, out _));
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

        Assert.True(FormsRuleConfigurationDocument.TryParse(TextContent.From(run.Text(Rules)), out var rules, out _));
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
            FormsDataModelSchemaDocument.TryParse(TextContent.From(run.Text(SchemaFile)), out var schema, out _)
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
        var finding = Assert.Single(step.Findings);
        Assert.Equal("layouts.expressionConflicts", finding.Code);
        Assert.True(FormsRuleConfigurationDocument.TryParse(TextContent.From(run.Text(Rules)), out var rules, out _));
        Assert.Single(rules.DataProcessing);
    }

    [Fact]
    public async Task ConnectedRulesFallBackTogetherAndStayInRuleConfiguration()
    {
        var app = BaseApp(
            """
            {
              "first": {
                "selectedFunction": "sum",
                "inputParams": { "a": "a" },
                "outParams": { "outParam0": "b" }
              },
              "second": {
                "selectedFunction": "sum",
                "inputParams": { "a": "b" },
                "outParams": { "outParam0": "total" }
              }
            }
            """,
            "var ruleHandlerObject = { sum: function(obj) { return (obj.a ? +obj.a : 0) + 1; } };"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        var step = run.Step("layouts.calculations");
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(2, step.Findings.Count);
        Assert.All(step.Findings, finding => Assert.Equal(FindingKind.Manual, finding.Kind));
        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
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

        Assert.True(FormsRuleConfigurationDocument.TryParse(TextContent.From(run.Text(Rules)), out var rules, out _));
        Assert.Equal(["bad"], rules.DataProcessing.Select(r => r.Id));
        Assert.Single(ReadCalculations(run));
    }
}
