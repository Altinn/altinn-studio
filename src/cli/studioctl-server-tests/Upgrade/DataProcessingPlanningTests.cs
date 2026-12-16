using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Cli.Upgrade.V8ToV9.RuleFunctions;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// Calculation planning, repeating-row generalization, selection rules, option-source guards, conflicts with existing
/// calculations or processors, processor name collisions, and multi-migration pipeline interactions of
/// <see cref="DataProcessing"/>.
/// </summary>
public sealed class DataProcessingPlanningTests
{
    private const string Normalize = "obj.a = obj.a ? +obj.a : 0; obj.b = obj.b ? +obj.b : 0;";
    private const string Sum = Normalize + "return obj.a + obj.b;";
    private const string CheckboxSum =
        "let sum = 0; obj.checkbox.split(',').forEach(id => { const key = `val${id}`; sum += obj[key] ? +obj[key] : 0; }); return sum;";
    private const string Rules = "App/ui/form/RuleConfiguration.json";
    private const string Handler = "App/ui/form/RuleHandler.js";
    private const string Page = "App/ui/form/layouts/page.json";
    private const string CalcFile = "App/models/model.calculation.json";
    private const string ProcessorFile = "App/logic/ConvertedLegacyRules/FormDataProcessor.cs";

    private const string ModelCode = """
        namespace TestModels
        {
            public class Root
            {
                public decimal? a { get; set; }
                public decimal? b { get; set; }
                public decimal? result { get; set; }
                public decimal? other { get; set; }
                public string? text { get; set; }
                public string? selection { get; set; }
                public System.Collections.Generic.List<decimal> numbers { get; set; } = [];
                public System.Collections.Generic.List<Root> rows { get; set; } = [];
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
                services.AddControllers();
            }
        }
        """;

    [Theory]
    [InlineData("if (obj.checkbox == null) return 0; " + CheckboxSum)]
    [InlineData(
        "if (obj.checkbox == null) return 0; let sum = 0; const ids = obj.checkbox.split(','); ids.forEach(id => { const key = `val${id}`; sum += obj[key] ? +obj[key] : 0; }); return sum;"
    )]
    [InlineData(
        "if (obj.checkbox == null) return 0; const key = 1; let sum = 0; obj.checkbox.split(',').forEach(id => { const key = `val${id}`; sum += obj[key] ? +obj[key] : 0; }); return sum + key;"
    )]
    [InlineData(
        "if (obj.checkbox == null) return 0; let sum = 0; obj.checkbox.split(',').forEach(id => { const key = `val${parseInt(id) + 0}`; sum += obj[key] ? +obj[key] : 0; }); return sum;"
    )]
    public async Task FiniteCheckboxSumConvertsDirectAndStoredSelections(string body)
    {
        var run = await UpgradeRun.Of(Snapshot(SelectionApp(body)), new DataProcessing());

        var step = run.Step("layouts.calculations");
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.DoesNotContain(step.Findings, f => f.Code == "layouts.expressionFallback");
        var calc = Assert.Single(ReadCalculations(run));
        Assert.Equal("result", calc.Field);
        Assert.Empty(ReadRuleIds(run));
    }

    [Theory]
    [InlineData(CheckboxSum)]
    [InlineData(
        "if (obj.checkbox == null) return 0; let sum = 0; obj.checkbox.split(',').forEach(id => { const key = `val${id}`; sum += obj[key] ? +obj[key] : 0; obj.val0 = 2; }); return sum;"
    )]
    [InlineData(
        "if (obj.checkbox == null) return 0; let sum = 0; obj.checkbox.split(',').forEach(id => { const key = `val${id}`; sum += obj[key] ? +obj[key] : 1; }); return sum;"
    )]
    [InlineData(
        "if (obj.checkbox == null) return 0; let sum = 0; obj.checkbox.split(',').forEach(id => { const key = `val${id}`; sum += obj[key] ? +obj[key] : 0; sum += 1; }); return sum;"
    )]
    [InlineData(
        "if (obj.checkbox == null) return 0; let sum = 0; obj.checkbox.split(',').forEach(obj => { sum += obj.val0 ? +obj.val0 : 0; }); return sum;"
    )]
    [InlineData(
        "if (obj.checkbox == null) return 0; let sum = 0; obj.checkbox.split(',').forEach(id => { const key = `val${id}`; sum += obj[key] ? +obj[key] : 0; }); return sum + key;"
    )]
    [InlineData(
        "if (obj.checkbox == null) return 0; let sum = 0; obj.checkbox.split(',').forEach(id => { const key = 'val0'; sum += obj[key] ? +obj[key] : 0; }); return sum;"
    )]
    public async Task UnsafeCallbackOrMissingNullGuardStaysOnFallback(string body)
    {
        var run = await UpgradeRun.Of(Snapshot(SelectionApp(body)), new DataProcessing());

        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
        Assert.Single(run.Step("layouts.calculations").Findings, f => f.Code == "layouts.expressionFallback");
    }

    [Fact]
    public async Task UnmappedOptionFieldStaysOnFallback()
    {
        var app = SelectionApp("if (obj.checkbox == null) return 0; " + CheckboxSum)
            .WithFile("App/options/choices.json", """[{"value":"0"},{"value":"1"},{"value":"2"}]""");

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
        var fallback = Assert.Single(
            run.Step("layouts.calculations").Findings,
            f => f.Code == "layouts.expressionFallback"
        );
        Assert.Contains(
            CalculationRejectedException.Describe(CalculationIssue.UnconfiguredInput, "val2"),
            fallback.Message,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("1e309")]
    [InlineData("-1e309")]
    public async Task NonFiniteLiteralsDoNotStopLaterCalculations(string literal)
    {
        var app = BaseApp(
            new() { ["unsupported"] = Rule("unsupported", "result"), ["sum"] = Rule("sum", "other") },
            "unsupported: function(obj) { return " + literal + "; }, sum: function(obj) { " + Sum + " }"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        var calc = Assert.Single(ReadCalculations(run));
        Assert.Equal("other", calc.Field);
        Assert.Contains(
            run.Step("layouts.calculations").Findings,
            f =>
                f.Code == "layouts.expressionFallback"
                && f.Message.Contains(
                    CalculationRejectedException.Describe(CalculationIssue.NonFiniteNumber),
                    StringComparison.Ordinal
                )
        );
        Assert.Equal(["unsupported"], ReadRuleIds(run));
    }

    [Theory]
    [InlineData("async function(obj) { return 1; }")]
    [InlineData("function*(obj) { return 1; }")]
    public async Task AsyncAndGeneratorFunctionsDoNotBecomeExpressions(string function)
    {
        var app = BaseApp(new() { ["calculate"] = Rule("calculate", "result") }, "calculate: " + function);

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
        Assert.Single(run.Step("layouts.calculations").Findings, f => f.Code == "layouts.expressionFallback");
    }

    [Fact]
    public async Task IndependentRulesUseExpressionsAndCSharpProcessor()
    {
        var app = BaseApp(
            new() { ["sum"] = Rule("sum", "result"), ["rounded"] = Rule("rounded", "other") },
            "sum: function(obj) { " + Sum + " }, rounded: function(obj) { return Math.floor(obj.a); }"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        var calc = Assert.Single(ReadCalculations(run));
        Assert.Equal("result", calc.Field);
        Assert.Equal(5d, Evaluate(calc.Expression, new() { ["a"] = 2, ["b"] = 3 }));
        var processor = run.Text(ProcessorFile);
        Assert.Contains("FormDataProcessor", processor, StringComparison.Ordinal);
        Assert.Contains("model.other = ", processor, StringComparison.Ordinal);
        Assert.DoesNotContain("model.result = ", processor, StringComparison.Ordinal);
        Assert.Empty(ReadRuleIds(run));
    }

    [Fact]
    public async Task DependentUnsupportedRulesStayTogetherInCSharp()
    {
        var app = BaseApp(
            new()
            {
                ["rounded"] = Rule("rounded", "other"),
                ["sum"] = Rule("sum", "result", new() { ["a"] = "other", ["b"] = "b" }),
            },
            "sum: function(obj) { " + Sum + " }, rounded: function(obj) { return Math.floor(obj.a); }"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
        var processor = run.Text(ProcessorFile);
        Assert.Contains("model.other = ", processor, StringComparison.Ordinal);
        Assert.Contains("model.result = ", processor, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnsupportedMultipleOutputsDoNotLeaveAnOverlappingExpressionWriter()
    {
        var multiple = new
        {
            selectedFunction = "sum",
            inputParams = new Dictionary<string, string> { ["a"] = "a", ["b"] = "b" },
            outParams = new Dictionary<string, string> { ["outParam0"] = "other", ["outParam1"] = "result" },
        };
        var app = BaseApp(
            new() { ["multiple"] = multiple, ["sum"] = Rule("sum", "result") },
            "sum: function(obj) { " + Sum + " }"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
    }

    [Fact]
    public async Task ChainedCalculationsKeepTheLegacyInputSnapshotInCSharp()
    {
        var app = BaseApp(
            new()
            {
                ["first"] = Rule("sum", "result"),
                ["second"] = Rule("sum", "other", new() { ["a"] = "result", ["b"] = "b" }),
            },
            "sum: function(obj) { " + Sum + " }"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        var fallbacks = run.Step("layouts.calculations")
            .Findings.Where(f => f.Code == "layouts.expressionFallback")
            .ToList();
        Assert.Equal(2, fallbacks.Count);
        Assert.Contains(
            fallbacks,
            f =>
                f.Message.Contains(
                    CalculationRejectedException.Describe(CalculationIssue.SharedSnapshot),
                    StringComparison.Ordinal
                )
        );
        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
        Assert.NotNull(run.Result.Find(AppPath.Parse(ProcessorFile)));
    }

    [Theory]
    [InlineData("rows[{0}].a", "rows[{0}].result", true)]
    [InlineData("a", "rows[{0}].result", true)]
    [InlineData("rows[1].a", "rows[1].result", true)]
    [InlineData("rows[{1}].a", "rows[{0}].result", false)]
    [InlineData("rows[{0}].a", "result", false)]
    public async Task RepeatingPathsPreserveRowScope(string input, string output, bool supported)
    {
        var app = BaseApp(
            new() { ["sum"] = Rule("sum", output, new() { ["a"] = input }) },
            "sum: function(obj) { " + Sum + " }"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(supported, run.Result.Find(AppPath.Parse(CalcFile)) is not null);
        if (supported)
        {
            var calc = Assert.Single(ReadCalculations(run));
            Assert.Equal(output.Replace("[{0}]", "", StringComparison.Ordinal), calc.Field);
            Assert.Equal(
                2d,
                Evaluate(calc.Expression, new() { [input.Replace("[{0}]", "", StringComparison.Ordinal)] = 2 })
            );
        }
    }

    [Theory]
    [InlineData("rows[0].rows[1].result", "rows[1].rows[1].result", "rows.rows[1].result")]
    public async Task NestedFixedRowsOnlyGeneralizeVaryingIndices(
        string firstTarget,
        string secondTarget,
        string expectedTarget
    )
    {
        var app = BaseApp(
            new()
            {
                ["first"] = Rule(
                    "sum",
                    firstTarget,
                    new() { ["a"] = firstTarget.Replace(".result", ".a", StringComparison.Ordinal) }
                ),
                ["second"] = Rule(
                    "sum",
                    secondTarget,
                    new() { ["a"] = secondTarget.Replace(".result", ".a", StringComparison.Ordinal) }
                ),
            },
            "sum: function(obj) { " + Sum + " }"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        var calc = Assert.Single(ReadCalculations(run));
        Assert.Equal(expectedTarget, calc.Field);
        Assert.Equal(
            4d,
            Evaluate(calc.Expression, new() { [expectedTarget.Replace(".result", ".a", StringComparison.Ordinal)] = 4 })
        );
        Assert.Empty(ReadRuleIds(run));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FixedRowsWithDifferentInputsOrFunctionsKeepTheirSpecificTargets(bool differentFunction)
    {
        var app = BaseApp(
            new()
            {
                ["first"] = Rule("sum", "rows[0].result", new() { ["a"] = "rows[0].a", ["b"] = "rows[0].b" }),
                ["second"] = Rule(
                    differentFunction ? "subtract" : "sum",
                    "rows[1].result",
                    new() { ["a"] = "rows[1].a", ["b"] = differentFunction ? "rows[1].b" : "b" }
                ),
            },
            "sum: function(obj) { " + Sum + " }, subtract: function(obj) { " + Normalize + "return obj.a - obj.b; }"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        var calcs = ReadCalculations(run).ToDictionary(c => c.Field, c => c.Expression, StringComparer.Ordinal);
        Assert.Equal(2, calcs.Count);
        Assert.Equal(5d, Evaluate(calcs["rows[0].result"], new() { ["rows[0].a"] = 2, ["rows[0].b"] = 3 }));
        Assert.Equal(
            differentFunction ? 3d : 12d,
            Evaluate(
                calcs["rows[1].result"],
                new()
                {
                    ["rows[1].a"] = 5,
                    ["rows[1].b"] = 2,
                    ["b"] = 7,
                }
            )
        );
    }

    [Fact]
    public async Task RulesReadingAnotherFixedRowAreNotGeneralized()
    {
        var app = BaseApp(
            new()
            {
                ["first"] = Rule("sum", "rows[0].result", new() { ["a"] = "rows[1].a" }),
                ["second"] = Rule("sum", "rows[1].result", new() { ["a"] = "rows[0].a" }),
            },
            "sum: function(obj) { " + Sum + " }"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        var calcs = ReadCalculations(run).ToDictionary(c => c.Field, c => c.Expression, StringComparer.Ordinal);
        Assert.Equal(2, calcs.Count);
        Assert.Equal(8d, Evaluate(calcs["rows[0].result"], new() { ["rows[1].a"] = 8 }));
    }

    [Theory]
    [InlineData("return obj.flag ? obj.flag + 1 : 0;")]
    [InlineData("return obj.flag ? obj.flag > '2' : false;")]
    [InlineData("let sum = 0; if (obj.flag) sum += obj.flag; return sum;")]
    [InlineData("return obj.flag?.includes('1') === undefined ? 1 : 0;")]
    public async Task NumericOptionMetadataDoesNotChangeStringAdditionOrOrdering(string body)
    {
        var app = BaseApp(
            new() { ["calculate"] = Rule("calculate", "result", new() { ["flag"] = "text" }) },
            "calculate: function(obj) { " + body + " }",
            pageJson: """{"data":{"layout":[{"id":"choice","type":"RadioButtons","dataModelBindings":{"simpleBinding":"text"},"options":[{"value":"1"},{"value":"10"}]}]}}"""
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
    }

    [Theory]
    [InlineData(
        "[{\"id\":\"c1\",\"type\":\"RadioButtons\",\"dataModelBindings\":{\"simpleBinding\":\"text\"},\"dataModelBindings\":{\"simpleBinding\":\"a\"},\"options\":[{\"value\":\"1\"}]}]"
    )]
    [InlineData(
        "[{\"id\":\"c1\",\"type\":\"RadioButtons\",\"dataModelBindings\":{\"simpleBinding\":\"text\"},\"source\":{},\"options\":[{\"value\":\"1\"}]}]"
    )]
    [InlineData(
        "[{\"id\":\"c1\",\"type\":\"RadioButtons\",\"dataModelBindings\":{\"simpleBinding\":\"text\"},\"optionsId\":\"also-set\",\"options\":[{\"value\":\"1\"}]}]"
    )]
    [InlineData(
        "[{\"id\":\"c1\",\"type\":\"RadioButtons\",\"dataModelBindings\":{\"simpleBinding\":\"text\"},\"optionsId\":\"dynamic\"}]"
    )]
    [InlineData(
        "[{\"id\":\"c1\",\"type\":\"RadioButtons\",\"dataModelBindings\":{\"simpleBinding\":\"text\"},\"options\":[{\"value\":\"1\"},{\"value\":\"other\"}]}]"
    )]
    [InlineData(
        "[{\"id\":\"c1\",\"type\":\"Checkboxes\",\"dataModelBindings\":{\"simpleBinding\":\"text\"},\"options\":[{\"value\":\"0\"},{\"value\":\"1\"}]}]"
    )]
    [InlineData(
        "[{\"id\":\"c1\",\"type\":\"RadioButtons\",\"dataModelBindings\":{\"simpleBinding\":\"text\"},\"options\":[{\"value\":\"0\"},{\"value\":\"1\"}]},{\"id\":\"c2\",\"type\":\"Input\",\"dataModelBindings\":{\"simpleBinding\":\"text\"}}]"
    )]
    [InlineData(
        "[{\"id\":\"c1\",\"type\":\"RadioButtons\",\"dataModelBindings\":{\"simpleBinding\":{\"field\":\"text\",\"dataType\":\"otherModel\"}},\"options\":[{\"value\":\"0\"},{\"value\":\"1\"}]}]"
    )]
    public async Task UnknownOrNonnumericOptionSourcesKeepNumericCoercionInCSharp(string components)
    {
        var app = BaseApp(
            new() { ["calculate"] = Rule("calculate", "result", new() { ["flag"] = "text" }) },
            "calculate: function(obj) { return obj.flag ? +obj.flag : 0; }",
            pageJson: "{\"data\":{\"layout\":" + components + "}}"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
        Assert.NotNull(run.Result.Find(AppPath.Parse(ProcessorFile)));
    }

    [Fact]
    public async Task ExpressionFallbackKeepsAReasonAndTheOwningRule()
    {
        var app = BaseApp(
            new() { ["a-rule"] = Rule("unsupported", "result") },
            "unsupported: function(obj) { return obj.a.toFixed(2); }"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        var finding = Assert.Single(
            run.Step("layouts.calculations").Findings,
            f => f.Code == "layouts.expressionFallback"
        );
        Assert.Equal(FindingKind.Info, finding.Kind);
        Assert.Equal(AppPath.Parse(Rules), Assert.Single(finding.Evidence).Path);
        Assert.Contains(
            "Layout set 'form', calculation 'unsupported' (a-rule)",
            finding.Message,
            StringComparison.Ordinal
        );
        Assert.Contains(
            CalculationRejectedException.Describe(CalculationIssue.Rounding),
            finding.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task MultipleProcessorsShareOneRegistrationProposalAndRepeatWithoutChanges()
    {
        const string fn = "round: function(obj) { return Math.floor(obj.a); }";
        var app = BaseApp(new() { ["first"] = Rule("round", "result") }, fn)
            .WithFile(
                AppPaths.LayoutSets,
                """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]},{"id":"other","dataType":"model","tasks":["Task_2"]}]}"""
            )
            .WithFile("App/ui/other/layouts/page.json", """{"data":{"layout":[]}}""")
            .WithFile(
                "App/ui/other/RuleConfiguration.json",
                RuleConfigJson(new() { ["second"] = Rule("round", "other") })
            )
            .WithFile("App/ui/other/RuleHandler.js", "var ruleHandlerObject = { " + fn + " };");

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        var step = run.Step("layouts.calculations");
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(2, step.Findings.Count(f => f.Code == "layouts.processorCreated"));
        var registration = Assert.Single(step.Findings, f => f.Code == "layouts.processorsRegistered");
        Assert.All(registration.Evidence, site => Assert.Equal(AppPath.Parse(AppPaths.Program), site.Path));
        Assert.Equal(["FormDataProcessor", "OtherDataProcessor"], registration.Evidence.Select(site => site.Symbol));

        var registered = run.Text(AppPaths.Program);
        Assert.Contains("IDataProcessor, FormDataProcessor>", registered, StringComparison.Ordinal);
        Assert.Contains("IDataProcessor, OtherDataProcessor>", registered, StringComparison.Ordinal);
        Assert.Single(
            registered.Split('\n'),
            line => line.Contains("using Altinn.App.Logic.ConvertedLegacyRules;", StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessorNameCollisionsConsiderOnlyLayoutsThatNeedCSharp(bool bothNeedProcessor)
    {
        var app = BaseApp(new() { ["floor"] = Rule("floor", "result") }, "floor: obj => { return Math.floor(obj.a); }")
            .WithFile(
                AppPaths.LayoutSets,
                """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]},{"id":"fo-rm","dataType":"model","tasks":["Task_2"]}]}"""
            )
            .WithFile("App/ui/fo-rm/layouts/page.json", """{"data":{"layout":[]}}""")
            .WithFile("App/ui/unrelated/layouts/page.json", """{"data":{"layout":[]}}""")
            .WithFile(
                "App/ui/fo-rm/RuleConfiguration.json",
                RuleConfigJson(new() { ["other"] = Rule("other", "other") })
            )
            .WithFile(
                "App/ui/fo-rm/RuleHandler.js",
                "var ruleHandlerObject = { other: obj => { "
                    + (bothNeedProcessor ? "return Math.floor(obj.a);" : Sum)
                    + " } };"
            );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing(), new RuleFiles());

        var step = run.Step("layouts.calculations");
        if (bothNeedProcessor)
        {
            Assert.Equal(StepStatus.Manual, step.Status);
            var collisions = step.Findings.Where(f => f.Code == "layouts.processorCollision").ToArray();
            Assert.Equal(2, collisions.Length);
            Assert.All(
                collisions,
                finding =>
                {
                    Assert.Equal(FindingKind.Manual, finding.Kind);
                    Assert.Contains("collides", finding.Message, StringComparison.Ordinal);
                    Assert.Equal(
                        [AppPath.Parse("App/ui/fo-rm"), AppPath.Parse("App/ui/form")],
                        finding.Evidence.Select(site => site.Path)
                    );
                }
            );
            Assert.Contains(collisions, f => f.Message.Contains("Layout set 'form'", StringComparison.Ordinal));
            Assert.Contains(collisions, f => f.Message.Contains("Layout set 'fo-rm'", StringComparison.Ordinal));
            Assert.Null(run.Result.Find(AppPath.Parse(ProcessorFile)));
            Assert.NotNull(run.Result.Find(AppPath.Parse(Handler)));
            Assert.NotNull(run.Result.Find(AppPath.Parse("App/ui/fo-rm/RuleHandler.js")));
        }
        else
        {
            Assert.Equal(StepStatus.Completed, step.Status);
            Assert.Contains("model.result = ", run.Text(ProcessorFile), StringComparison.Ordinal);
            var calc = Assert.Single(ReadCalculations(run));
            Assert.Equal("other", calc.Field);
            Assert.Equal(5d, Evaluate(calc.Expression, new() { ["a"] = 2, ["b"] = 3 }));
            Assert.Null(run.Result.Find(AppPath.Parse(Handler)));
            Assert.Null(run.Result.Find(AppPath.Parse("App/ui/fo-rm/RuleHandler.js")));
        }
    }

    [Fact]
    public async Task ExistingIdenticalProcessorFileRemovesRulesWithoutConflict()
    {
        var firstApp = BaseApp(
            new() { ["r"] = Rule("rounded", "result") },
            "rounded: function(obj) { return Math.floor(obj.a); }"
        );
        var firstRun = await UpgradeRun.Of(Snapshot(firstApp), new DataProcessing());
        var generatedCode = firstRun.Text(ProcessorFile);

        var secondRun = await UpgradeRun.Of(
            Snapshot(firstApp.WithFile(ProcessorFile, generatedCode)),
            new DataProcessing()
        );

        var step = secondRun.Step("layouts.calculations");
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Contains(step.Findings, f => f.Code == "layouts.processorCreated" && f.Kind == FindingKind.Changed);
        Assert.Equal(generatedCode, secondRun.Text(ProcessorFile));
        Assert.Empty(ReadRuleIds(secondRun));
    }

    [Fact]
    public async Task ExistingProcessorWithLineEndingDifferenceOnlyRemovesRulesWithoutConflict()
    {
        var firstApp = BaseApp(
            new() { ["r"] = Rule("rounded", "result") },
            "rounded: function(obj) { return Math.floor(obj.a); }"
        );
        var firstRun = await UpgradeRun.Of(Snapshot(firstApp), new DataProcessing());
        var crlfCode = firstRun
            .Text(ProcessorFile)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\n", "\r\n", StringComparison.Ordinal);

        var secondRun = await UpgradeRun.Of(Snapshot(firstApp.WithFile(ProcessorFile, crlfCode)), new DataProcessing());

        var step = secondRun.Step("layouts.calculations");
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.DoesNotContain(step.Findings, f => f.Code == "layouts.processorConflict");
        Assert.Equal(crlfCode, secondRun.Text(ProcessorFile));
        Assert.Empty(ReadRuleIds(secondRun));
    }

    [Theory]
    [InlineData("1e309")]
    [InlineData("-1e309")]
    [InlineData("Math.floor(1e100)")]
    public async Task OutOfRangeProcessorLiteralRetainsTheRuleAcrossReruns(string expression)
    {
        var app = BaseApp(
            new() { ["overflow"] = Rule("oversized", "result"), ["other"] = Rule("roundDown", "other") },
            "oversized: function(obj) { return "
                + expression
                + "; }, roundDown: function(obj) { return Math.floor(obj.a); }"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        var step = run.Step("layouts.calculations");
        Assert.Equal(StepStatus.Manual, step.Status);
        var processor = run.Text(ProcessorFile);
        Assert.Contains("model.other = ", processor, StringComparison.Ordinal);
        Assert.DoesNotContain("model.result = ", processor, StringComparison.Ordinal);
        Assert.DoesNotContain("TODO: Manual conversion required", processor, StringComparison.Ordinal);

        var review = Assert.Single(step.Findings, f => f.Code == "layouts.processorRules");
        Assert.Equal(FindingKind.Manual, review.Kind);
        Assert.Contains(
            "Numeric literal is outside the range of a C# decimal.",
            review.Message,
            StringComparison.Ordinal
        );
        Assert.Equal([AppPath.Parse(Rules)], review.Evidence.Select(e => e.Path));
        // Only the failing rule stays in RuleConfiguration.json; the converted rule was removed.
        Assert.Equal(["overflow"], ReadRuleIds(run));
    }

    [Fact]
    public async Task AmbiguousExistingProcessorIsNotOverwrittenWhenTheOtherLayoutHasNoRules()
    {
        const string original = "public class FormDataProcessor { }";
        var app = BaseApp(new() { ["floor"] = Rule("floor", "result") }, "floor: obj => { return Math.floor(obj.a); }")
            .WithFile("App/ui/fo-rm/layouts/page.json", """{"data":{"layout":[]}}""")
            .WithFile(ProcessorFile, original);

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing(), new RuleFiles());

        var step = run.Step("layouts.calculations");
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Contains(
            step.Findings,
            f => f.Code == "layouts.processorCollision" && f.Message.Contains("collides", StringComparison.Ordinal)
        );
        Assert.Equal(original, run.Text(ProcessorFile));
        Assert.NotNull(run.Result.Find(AppPath.Parse(Handler)));
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("self")]
    [InlineData("backwards")]
    [InlineData("cross-layout")]
    public async Task ConflictingCalculationsStayInCSharp(string scenario)
    {
        Dictionary<string, string>? firstInputs = null;
        if (scenario is "self" or "backwards")
            firstInputs = new Dictionary<string, string> { ["a"] = scenario == "self" ? "result" : "other" };
        var secondInputs = scenario == "cross-layout" ? new Dictionary<string, string> { ["a"] = "result" } : null;
        var first = Rule("sum", "result", firstInputs);
        var second = Rule("sum", scenario == "duplicate" ? "result" : "other", secondInputs);

        TestApp app;
        if (scenario == "cross-layout")
        {
            app = BaseApp(new() { ["first"] = first }, "sum: function(obj) { " + Sum + " }")
                .WithFile(
                    AppPaths.LayoutSets,
                    """{"sets":[{"id":"form","dataType":"model"},{"id":"otherForm","dataType":"model"}]}"""
                )
                .WithFile("App/ui/otherForm/RuleConfiguration.json", RuleConfigJson(new() { ["second"] = second }))
                .WithFile(
                    "App/ui/otherForm/RuleHandler.js",
                    "var ruleHandlerObject = { sum: function(obj) { " + Sum + " } };"
                );
        }
        else
        {
            app = BaseApp(new() { ["first"] = first, ["second"] = second }, "sum: function(obj) { " + Sum + " }");
        }

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        if (scenario == "self")
        {
            var calc = Assert.Single(ReadCalculations(run));
            Assert.Equal("other", calc.Field);
        }
        else
            Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
    }

    [Fact]
    public async Task ExistingCalculationFileIsPreservedAndConflictsRequireManualWork()
    {
        var app = BaseApp(new() { ["sum"] = Rule("sum", "result") }, "sum: function(obj) { " + Sum + " }")
            .WithFile(
                CalcFile,
                """{"$schema":"existing-schema","custom":42,"calculations":[{"field":"other","expression":7}]}"""
            );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        var document = JsonNode.Parse(run.Text(CalcFile));
        Assert.Equal("existing-schema", document?["$schema"]?.GetValue<string>());
        Assert.Equal(42, document?["custom"]?.GetValue<int>());
        Assert.Equal(7, document?["calculations"]?[0]?["expression"]?.GetValue<int>());
        Assert.Equal(2, ReadCalculations(run).Count);

        var conflictingApp = BaseApp(new() { ["sum"] = Rule("sum", "other") }, "sum: function(obj) { " + Sum + " }")
            .WithFile(CalcFile, run.Text(CalcFile));
        var conflict = await UpgradeRun.Of(Snapshot(conflictingApp), new DataProcessing());

        Assert.Equal(StepStatus.Manual, conflict.Step("layouts.calculations").Status);
        Assert.Contains(conflict.Step("layouts.calculations").Findings, f => f.Code == "layouts.expressionConflicts");
        Assert.Equal(run.Text(CalcFile), conflict.Text(CalcFile));
        Assert.Equal(["sum"], ReadRuleIds(conflict));
    }

    [Fact]
    public async Task ExistingOrderedCalculationsKeepRepeatedFieldsAndAppendNewRulesOnce()
    {
        var app = BaseApp(new() { ["sum"] = Rule("sum", "result") }, "sum: function(obj) { " + Sum + " }")
            .WithFile(
                CalcFile,
                """{"calculations":[{"field":"other","expression":7},{"field":"other","expression":8}]}"""
            );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        var items = ReadCalculations(run);
        Assert.Equal(["other", "other", "result"], items.Select(item => item.Field));
        Assert.Equal(7d, Evaluate(items[0].Expression, new()));
        Assert.Equal(8d, Evaluate(items[1].Expression, new()));
        Assert.Equal(5d, Evaluate(items[2].Expression, new() { ["a"] = 2, ["b"] = 3 }));
    }

    [Fact]
    public async Task MatchingExpressionWithAnotherWriterRequiresManualResolution()
    {
        var firstApp = BaseApp(new() { ["sum"] = Rule("sum", "result") }, "sum: function(obj) { " + Sum + " }");
        var firstRun = await UpgradeRun.Of(Snapshot(firstApp), new DataProcessing());
        var document = JsonNode.Parse(firstRun.Text(CalcFile)) ?? throw new InvalidOperationException();
        document["calculations"]?.AsArray().Add(new JsonObject { ["field"] = "result", ["expression"] = 99 });
        var withExtra = document.ToJsonString();

        var conflict = await UpgradeRun.Of(Snapshot(firstApp.WithFile(CalcFile, withExtra)), new DataProcessing());

        Assert.Equal(StepStatus.Manual, conflict.Step("layouts.calculations").Status);
        Assert.Contains(conflict.Step("layouts.calculations").Findings, f => f.Code == "layouts.expressionConflicts");
        Assert.Equal(withExtra, conflict.Text(CalcFile));
        Assert.Equal(["sum"], ReadRuleIds(conflict));
    }

    [Fact]
    public async Task UpgradePipelineNormalizesV8CalculationsBeforeAddingLegacyRules()
    {
        var app = BaseApp(new() { ["sum"] = Rule("sum", "result") }, "sum: function(obj) { " + Sum + " }")
            .WithFile(CalcFile, """{"calculations":{"other":{"expression":7,},},} // Existing v8 calculation""");

        var run = await UpgradeRun.Of(Snapshot(app), new CalculationLists(), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        var items = ReadCalculations(run);
        Assert.Equal(["other", "result"], items.Select(item => item.Field));
        Assert.Equal(7d, Evaluate(items[0].Expression, new()));
        Assert.Equal(5d, Evaluate(items[1].Expression, new() { ["a"] = 2, ["b"] = 3 }));
        Assert.Null(run.Result.Find(AppPath.Parse(ProcessorFile)));
    }

    [Theory]
    [InlineData("\"result\"")]
    [InlineData("target")]
    public async Task ExistingProcessorAndMatchingExpressionRequireManualConflictResolution(string target)
    {
        var firstApp = BaseApp(new() { ["sum"] = Rule("sum", "result") }, "sum: function(obj) { " + Sum + " }");
        var firstRun = await UpgradeRun.Of(Snapshot(firstApp), new DataProcessing());
        var calcText = firstRun.Text(CalcFile);

        var secondApp = firstApp
            .WithFile(CalcFile, calcText)
            .WithFile(
                ProcessorFile,
                "class FormDataProcessor { void Calculate(dynamic wrapper, string target) { wrapper.Set("
                    + target
                    + ", 5); } }"
            );
        var conflict = await UpgradeRun.Of(Snapshot(secondApp), new DataProcessing());

        Assert.Equal(StepStatus.Manual, conflict.Step("layouts.calculations").Status);
        Assert.Contains(conflict.Step("layouts.calculations").Findings, f => f.Code == "layouts.expressionConflicts");
        Assert.Equal(calcText, conflict.Text(CalcFile));
        Assert.Equal(["sum"], ReadRuleIds(conflict));
    }

    [Fact]
    public async Task ExistingExpressionWithNewUnsupportedDependencyKeepsConnectedRulesForManualMigration()
    {
        var firstApp = BaseApp(new() { ["sum"] = Rule("sum", "result") }, "sum: function(obj) { " + Sum + " }");
        var firstRun = await UpgradeRun.Of(Snapshot(firstApp), new DataProcessing());
        var calcText = firstRun.Text(CalcFile);

        var secondApp = BaseApp(
                new()
                {
                    ["sum"] = Rule("sum", "result"),
                    ["rounded"] = Rule("rounded", "other", new() { ["a"] = "result" }),
                },
                "sum: function(obj) { " + Sum + " }, rounded: function(obj) { return Math.floor(obj.a); }"
            )
            .WithFile(CalcFile, calcText);

        var run = await UpgradeRun.Of(Snapshot(secondApp), new DataProcessing());

        Assert.Equal(StepStatus.Manual, run.Step("layouts.calculations").Status);
        Assert.Equal(2, run.Step("layouts.calculations").Findings.Count(f => f.Code == "layouts.expressionConflicts"));
        Assert.Equal(calcText, run.Text(CalcFile));
        Assert.Null(run.Result.Find(AppPath.Parse(ProcessorFile)));
        Assert.Equal(["sum", "rounded"], ReadRuleIds(run));
    }

    [Fact]
    public async Task ProcessorAndMigratedUiUseTheSameCaseSensitiveModel()
    {
        var app = TaskBindingApps
            .FormLayout.WithFile("App/models/Root.cs", ModelCode)
            .WithFile(AppPaths.Program, DefaultProgram)
            .WithFile(Rules, RuleConfigJson(new() { ["rounded"] = Rule("rounded", "other") }))
            .WithFile(Handler, "var ruleHandlerObject = { rounded: function(obj) { return Math.floor(obj.a); } };");

        var run = await UpgradeRun.Of(
            Snapshot(app),
            new LayoutComponents(),
            new RuleConfigurations(),
            new OrganizationLookups(),
            new BindingNames(),
            new DeprecatedLayoutProperties(),
            new ConditionalRendering(),
            new DataProcessing(),
            new RuleFiles(),
            new TaskFolders()
        );

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        var processor = run.Text(ProcessorFile);
        Assert.Contains("using TestModels;", processor, StringComparison.Ordinal);
        Assert.Contains("if (data is Root model)", processor, StringComparison.Ordinal);
        Assert.True(
            FormsUiSettingsDocument.TryParse(
                TextContent.From(run.Text("App/ui/Task_1/Settings.json")),
                out var settings,
                out _
            )
        );
        Assert.True(new V9UiSettingsParser(settings).TryParse(out var parsed, out _));
        Assert.Equal("model", parsed.DefaultDataType);
        Assert.Null(run.Result.Find(AppPath.Parse(AppPaths.LayoutSets)));
    }

    [Fact]
    public async Task AmbiguousModelDeclarationsKeepTheProcessorSources()
    {
        var app = BaseApp(new() { ["sum"] = Rule("sum", "result") }, "sum: function(obj) { " + Sum + " }")
            .WithFile(
                AppPaths.Metadata,
                """{"dataTypes":[{"id":"model","appLogic":{"classRef":"Other.Model","ClassRef":"TestModels.Root"}}]}"""
            )
            .WithFile(
                AppPaths.Process,
                """<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:a="http://altinn.no/process"><process><task id="Task_1"><extensionElements><a:taskExtension><a:taskType>data</a:taskType></a:taskExtension></extensionElements></task></process></definitions>"""
            );
        var originalConfig = app.ReadText(Rules);
        var originalHandler = app.ReadText(Handler);

        var run = await UpgradeRun.Of(
            Snapshot(app),
            new LayoutComponents(),
            new RuleConfigurations(),
            new OrganizationLookups(),
            new BindingNames(),
            new DeprecatedLayoutProperties(),
            new ConditionalRendering(),
            new DataProcessing(),
            new RuleFiles(),
            new TaskFolders()
        );

        Assert.Contains(
            run.Step("layouts.calculations").Findings,
            f =>
                f.Code == "layouts.processorModel"
                && f.Message.Contains("Layout set 'form'", StringComparison.Ordinal)
                && f.Evidence.Any(site => site.Path == AppPath.Parse(Rules))
        );
        Assert.Equal(originalHandler, run.Text(Handler));
        Assert.Equal(originalConfig, run.Text(Rules));
        Assert.NotNull(run.Result.Find(AppPath.Parse(AppPaths.LayoutSets)));
        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
    }

    [Fact]
    public async Task UpgradePipelineWritesExpressionsAndOnlyRegistersResidualProcessor()
    {
        var app = BaseApp(
            new() { ["sum"] = Rule("sum", "result"), ["rounded"] = Rule("rounded", "other") },
            "sum: function(obj) { " + Sum + " }, rounded: function(obj) { return Math.floor(obj.a); }"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing(), new RuleFiles());

        var calc = Assert.Single(ReadCalculations(run));
        Assert.Equal("result", calc.Field);
        Assert.Equal(5d, Evaluate(calc.Expression, new() { ["a"] = 2, ["b"] = 3 }));
        var processor = run.Text(ProcessorFile);
        Assert.Contains("model.other = ", processor, StringComparison.Ordinal);
        Assert.DoesNotContain("model.result = ", processor, StringComparison.Ordinal);
        Assert.Contains("ServiceDescriptor.Transient<IDataProcessor, FormDataProcessor>", run.Text(AppPaths.Program));
        Assert.Null(run.Result.Find(AppPath.Parse(Handler)));
        Assert.Null(run.Result.Find(AppPath.Parse(Rules)));
    }

    [Fact]
    public async Task RepeatingScalarNullOutputDoesNotClearTheEntireCollection()
    {
        var app = BaseApp(new() { ["clear"] = Rule("clear", "numbers[{0}]") }, "clear: function(obj) { return null; }");

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
        Assert.Contains(
            run.Step("layouts.calculations").Findings,
            f =>
                f.Code == "layouts.expressionFallback"
                && f.Message.Contains(
                    CalculationRejectedException.Describe(CalculationIssue.RepeatingScalar),
                    StringComparison.Ordinal
                )
        );
    }

    [Theory]
    [InlineData("not json", true)]
    [InlineData("{\"calculations\":{}}", false)]
    [InlineData("{\"calculations\":[null]}", false)]
    [InlineData("{\"calculations\":[{\"field\":\"other\"}]}", false)]
    public async Task InvalidExistingCalculationFileIsPreservedAndRequiresManualWork(string content, bool blocksEngine)
    {
        var app = BaseApp(new() { ["sum"] = Rule("sum", "result") }, "sum: function(obj) { " + Sum + " }")
            .WithFile(CalcFile, content);

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        var step = run.Step("layouts.calculations");
        Assert.Equal(content, run.Text(CalcFile));
        Assert.Equal(["sum"], ReadRuleIds(run));
        if (blocksEngine)
        {
            Assert.Equal(StepStatus.Blocked, step.Status);
            Assert.Contains(run.Findings, f => f.Code == "file.unreadable");
        }
        else
        {
            Assert.Equal(StepStatus.Manual, step.Status);
            Assert.Contains(step.Findings, f => f.Code == "layouts.expressionConflicts");
            var fallback = Assert.Single(step.Findings, f => f.Code == "layouts.expressionFallback");
            Assert.Contains(
                CalculationRejectedException.Describe(CalculationIssue.ConfigurationUnreadable),
                fallback.Message,
                StringComparison.Ordinal
            );
        }
    }

    [Fact]
    public async Task ExpressionOnlyUpgradeDoesNotRegisterADataProcessor()
    {
        var app = BaseApp(new() { ["sum"] = Rule("sum", "result") }, "sum: function(obj) { " + Sum + " }");

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing(), new RuleFiles());

        var calc = Assert.Single(ReadCalculations(run));
        Assert.Equal(5d, Evaluate(calc.Expression, new() { ["a"] = 2, ["b"] = 3 }));
        Assert.Null(run.Result.Find(AppPath.Parse(ProcessorFile)));
        Assert.DoesNotContain("FormDataProcessor", run.Text(AppPaths.Program), StringComparison.Ordinal);
        Assert.Null(run.Result.Find(AppPath.Parse(Rules)));
        Assert.Null(run.Result.Find(AppPath.Parse(Handler)));
    }

    [Fact]
    public async Task ResumedUpgradeKeepsExpressionsSeparateFromResidualCSharp()
    {
        var configJson = JsonSerializer.Serialize(
            new
            {
                data = new
                {
                    ruleConnection = new Dictionary<string, object>
                    {
                        ["sum"] = Rule("sum", "result"),
                        ["rounded"] = Rule("rounded", "other"),
                    },
                    conditionalRendering = new Dictionary<string, object>
                    {
                        ["keep"] = new
                        {
                            selectedFunction = "unsupported",
                            selectedAction = "Hide",
                            selectedFields = new Dictionary<string, string> { ["target"] = "target" },
                        },
                    },
                },
            }
        );
        var app = BaseApp(new(), "")
            .WithFile(Rules, configJson)
            .WithFile(
                Page,
                """{"data":{"layout":[{"id":"target","type":"Input","dataModelBindings":{"simpleBinding":"a"}}]}}"""
            )
            .WithFile(
                Handler,
                "var ruleHandlerObject = { sum: function(obj) { "
                    + Sum
                    + " }, rounded: function(obj) { return Math.floor(obj.a); } }; "
                    + "var conditionalRuleHandlerObject = { unsupported: function(obj) { return new Date(); } };"
            );

        var run = await UpgradeRun.Of(Snapshot(app), new ConditionalRendering(), new DataProcessing(), new RuleFiles());

        Assert.NotNull(run.Result.Find(AppPath.Parse(Rules)));
        Assert.Empty(ReadRuleIds(run));
        var calc = Assert.Single(ReadCalculations(run));
        Assert.Equal("result", calc.Field);
        var processor = run.Text(ProcessorFile);
        Assert.Contains("model.other = ", processor, StringComparison.Ordinal);
        Assert.DoesNotContain("model.result = ", processor, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rows[0].result", "rows[2].result")]
    [InlineData("rows[0].rows[0].result", "rows[1].rows[1].result")]
    public async Task SparseAndDiagonalTargetsKeepTheirOriginalRows(string firstTarget, string secondTarget)
    {
        var app = BaseApp(
            new()
            {
                ["first"] = Rule(
                    "sum",
                    firstTarget,
                    new() { ["a"] = firstTarget.Replace(".result", ".a", StringComparison.Ordinal) }
                ),
                ["second"] = Rule(
                    "sum",
                    secondTarget,
                    new() { ["a"] = secondTarget.Replace(".result", ".a", StringComparison.Ordinal) }
                ),
            },
            "sum: function(obj) { " + Sum + " }"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        var fields = ReadCalculations(run).Select(c => c.Field).ToArray();
        Assert.Equal([firstTarget, secondTarget], fields);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RulesWithoutMappedInputsRemainInactive(bool emptyBinding)
    {
        var inputs = emptyBinding ? new Dictionary<string, string> { ["a"] = "" } : new Dictionary<string, string>();
        var app = BaseApp(
            new() { ["constant"] = Rule("constant", "result", inputs) },
            "constant: function(obj) { return 7; }"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
        Assert.Null(run.Result.Find(AppPath.Parse(ProcessorFile)));
        Assert.Equal(["constant"], ReadRuleIds(run));
    }

    [Fact]
    public async Task RejectedRowMappingDoesNotHideLaterDependencies()
    {
        var app = BaseApp(
            new()
            {
                ["first"] = Rule("sum", "result"),
                ["second"] = Rule("sum", "other", new() { ["a"] = "rows[{0}].a", ["b"] = "result" }),
            },
            "sum: function(obj) { " + Sum + " }"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
    }

    [Fact]
    public async Task ExistingCalculationsKeepCommentsAndCaseInsensitiveKeysWhenAppending()
    {
        var app = BaseApp(new() { ["sum"] = Rule("sum", "result") }, "sum: function(obj) { " + Sum + " }")
            .WithFile(
                CalcFile,
                """
                {"Calculations":[{"Field":"other","Expression":7} // Keep this calculation's explanation.
                ]}
                """
            );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        var updated = run.Text(CalcFile);
        Assert.Contains("// Keep this calculation's explanation.", updated, StringComparison.Ordinal);
        var items = ReadCalculations(run);
        Assert.Equal(["other", "result"], items.Select(item => item.Field));
        Assert.Equal(7d, Evaluate(items[0].Expression, new()));
        Assert.Equal(5d, Evaluate(items[1].Expression, new() { ["a"] = 2, ["b"] = 3 }));
    }

    [Fact]
    public async Task AmbiguousCalculationPropertyCasingBlocksMigrationWithoutModifyingFile()
    {
        const string original = """{"calculations":[],"Calculations":[]}""";
        var app = BaseApp(new() { ["sum"] = Rule("sum", "result") }, "sum: function(obj) { " + Sum + " }")
            .WithFile(CalcFile, original);

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        var step = run.Step("layouts.calculations");
        Assert.Equal(StepStatus.Blocked, step.Status);
        Assert.Contains(
            run.Findings,
            f => f.Code == "file.unreadablePart" && f.Evidence.Any(e => e.Symbol == "/calculations")
        );
        Assert.Equal(original, run.Text(CalcFile));
        Assert.Equal(["sum"], ReadRuleIds(run));
    }

    [Fact]
    public async Task DigitPrefixedLayoutRecognizesItsExistingGeneratedProcessor()
    {
        const string existing = "class Layout1formDataProcessor { }";
        var app = BaseApp(new(), "")
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"1-form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile("App/logic/ConvertedLegacyRules/Layout1formDataProcessor.cs", existing)
            .WithFile("App/ui/1-form/RuleConfiguration.json", RuleConfigJson(new() { ["sum"] = Rule("sum", "result") }))
            .WithFile(
                "App/ui/1-form/RuleHandler.js",
                "var ruleHandlerObject = { sum: function(obj) { " + Sum + " } };"
            );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
        Assert.Equal(existing, run.Text("App/logic/ConvertedLegacyRules/Layout1formDataProcessor.cs"));
        Assert.Contains(run.Step("layouts.calculations").Findings, f => f.Code == "layouts.processorConflict");
    }

    private static TestApp BaseApp(
        Dictionary<string, object> rules,
        string functionsJs,
        string pageJson = """{"data":{"layout":[]}}"""
    ) =>
        TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","appLogic":{"classRef":"TestModels.Root"}}]}""")
            .WithFile("App/models/Root.cs", ModelCode)
            .WithFile(AppPaths.Program, DefaultProgram)
            .WithFile(Page, pageJson)
            .WithFile(Rules, RuleConfigJson(rules))
            .WithFile(Handler, "var ruleHandlerObject = { " + functionsJs + " };");

    private static TestApp SelectionApp(string body) =>
        BaseApp(
                new()
                {
                    ["calculate"] = Rule(
                        "calculate",
                        "result",
                        new()
                        {
                            ["checkbox"] = "selection",
                            ["val0"] = "a",
                            ["val1"] = "b",
                        }
                    ),
                },
                "calculate: function(obj) { " + body + " }",
                pageJson: """{"data":{"layout":[{"id":"choices","type":"Checkboxes","dataModelBindings":{"simpleBinding":"selection"},"optionsId":"choices"}]}}"""
            )
            .WithFile("App/options/choices.json", """[{"value":"0"},{"value":"1"}]""");

    private static object Rule(string function, string target, Dictionary<string, string>? inputs = null) =>
        new
        {
            selectedFunction = function,
            inputParams = inputs ?? new Dictionary<string, string> { ["a"] = "a", ["b"] = "b" },
            outParams = new Dictionary<string, string> { ["outParam0"] = target },
        };

    private static string RuleConfigJson(Dictionary<string, object> rules) =>
        JsonSerializer.Serialize(new { data = new { ruleConnection = rules } });

    private static AppSnapshot Snapshot(TestApp app) => UpgradeRun.Snapshot(app).Given(V8Code.Analysis, null);

    private static ValueList<V9Calculation> ReadCalculations(UpgradeRun run)
    {
        Assert.True(
            FormsCalculationsDocument.TryParse(TextContent.From(run.Text(CalcFile)).Encode(), out var document, out _)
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

    private static string[] ReadRuleIds(UpgradeRun run, string path = Rules)
    {
        Assert.True(
            FormsRuleConfigurationDocument.TryParse(TextContent.From(run.Text(path)).Encode(), out var doc, out _)
        );
        return [.. doc.DataProcessing.Select(r => r.Id)];
    }

    private static object? Evaluate(FormsExpression expression, JsonObject data) =>
        CalculationExpressionConverterTests.Evaluate(expression, data);
}
