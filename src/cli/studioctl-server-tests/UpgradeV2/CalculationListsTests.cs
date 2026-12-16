using System.Text;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class CalculationListsTests
{
    private const string Id = "app.calculationLists";
    private const string Model = "App/models/model.calculation.json";

    private static Task<UpgradeRun> Run(string calculations) =>
        UpgradeRun.Of(TestApp.Empty().WithFile(Model, calculations), new CalculationLists());

    [Fact]
    public async Task WritesCalculationsKeyedByFieldAsAListAndKeepsCommentsAndLayout()
    {
        var run = await Run(
            """
            {
              "$schema": "https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/calculation/calculation.schema.v1.json",
              // Totals
              "calculations": {
                "skjema.total": {
                  // Price times quantity
                  "expression": ["multiply", ["dataModel", "skjema.price"], ["dataModel", "skjema.quantity"]],
                },
                "skjema.rows.label": { "expression": ["argv", 0] },
                "skjema.\"quoted\"": {"expression": "fixed"},
              },
            }
            """
        );

        Assert.Equal(
            """
            {
              "$schema": "https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/calculation/calculation.schema.v1.json",
              // Totals
              "calculations": [
                {
                  "field": "skjema.total",
                  // Price times quantity
                  "expression": ["multiply", ["dataModel", "skjema.price"], ["dataModel", "skjema.quantity"]],
                },
                { "field": "skjema.rows.label", "expression": ["argv", 0] },
                {"field": "skjema.\"quoted\"","expression": "fixed"},
              ],
            }
            """,
            run.Text(Model)
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("layouts.calculationList", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.Equal(new Evidence(AppPath.Parse(Model), Symbol: "calculations"), finding.Evidence[0]);
    }

    [Theory]
    [InlineData(
        "{\"calculations\":{\"a\": // why\n {\"expression\":1}}}",
        "{\"calculations\":[// why\n {\"field\": \"a\",\"expression\":1}]}"
    )]
    [InlineData(
        """{"calculations":{"a": /* keep me */ {"expression":1}}}""",
        """{"calculations":[/* keep me */ {"field": "a","expression":1}]}"""
    )]
    [InlineData(
        """{"calculations":{"a": {/* c */ "expression":1}}}""",
        """{"calculations":[{"field": "a",/* c */ "expression":1}]}"""
    )]
    [InlineData(
        "{\r\n\t\"calculations\": {\r\n\t\t\"a\": {\r\n\t\t\t\"expression\": 1\r\n\t\t}\r\n\t}\r\n}\r\n",
        "{\r\n\t\"calculations\": [\r\n\t\t{\r\n\t\t\t\"field\": \"a\",\r\n\t\t\t\"expression\": 1\r\n\t\t}\r\n\t]\r\n}\r\n"
    )]
    [InlineData("""{"calculations":{}}""", """{"calculations":[]}""")]
    [InlineData("""{"Calculations":{"a":{"expression":1}}}""", """{"Calculations":[{"field": "a","expression":1}]}""")]
    [InlineData(
        """{"calculations":{"a":{"expression":1,"description":"x","Hidden":true}}}""",
        """{"calculations":[{"field": "a","expression":1,"description":"x","Hidden":true}]}"""
    )]
    public async Task KeepsWhatIsWrittenAroundEachCalculation(string calculations, string expected)
    {
        var run = await Run(calculations);

        Assert.Equal(expected, run.Text(Model));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
    }

    [Theory]
    [InlineData("""{"calculations":{"Total":{"expression":1,"field":"Total","Field":"Other"}}}""")]
    [InlineData("""{"calculations":{"a":{"expression":1},"Total":{"expression":2,"field":"Total","field":"Other"}}}""")]
    public async Task ARepeatedFieldLeavesTheWholeFileForManualCorrection(string calculations)
    {
        var run = await Run(calculations);

        Assert.Equal(calculations, run.Text(Model));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Empty(step.ChangedFiles);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("layouts.calculationListProblems", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains("Total", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFieldWrittenInACalculationIsTheFieldV8SetIt()
    {
        // v8 reads no field in a calculation, only the name it is written under.
        var run = await Run("""{ "calculations": { "a": { "expression": 1, "field": "other" } } }""");

        Assert.Equal("""{ "calculations": [ { "expression": 1, "field": "a" } ] }""", run.Text(Model));
    }

    [Fact]
    public async Task AFileWithoutCalculationsGetsTheEmptyListV9Needs()
    {
        var run = await Run("""{ "$schema": "x" }""");

        Assert.Equal("""{ "$schema": "x", "calculations": [] }""", run.Text(Model));
        Assert.Equal("layouts.calculationList", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Theory]
    [InlineData("""{ "calculations": { "": { "expression": 1 } } }""")]
    [InlineData("""{ "calculations": { "a": { "expression": 1 }, " ": { "expression": 1 } } }""")]
    public async Task ACalculationWithoutAFieldIsLeftToAPerson(string calculations)
    {
        var run = await Run(calculations);

        Assert.Equal(calculations, run.Text(Model));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Empty(step.ChangedFiles);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("layouts.calculationListProblems", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains("run the upgrade again", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"calculations":{"a":{"expression":1},"b":{ },"c":{ /* todo */ }}}""")]
    [InlineData("""{ "calculations": { "a": null } }""")]
    [InlineData("""{ "calculations": { "a": ["dataModel", "b"] } }""")]
    [InlineData("""{ "calculations": [{ "field": "a", "expression": 1 }] }""")]
    [InlineData("""{ "calculations": [] }""")]
    public async Task LeavesWithoutAWordAFileWithACalculationV8CannotReadOrCalculationsThatAreAList(string calculations)
    {
        var run = await Run(calculations);

        Assert.Equal(calculations, run.Text(Model));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData("""{ "calculations": null }""")]
    [InlineData("""{ "calculations": "a" }""")]
    [InlineData("""{ "calculations": { "a": { "expression": 1 } }, "Calculations": [] }""")]
    [InlineData("[]")]
    [InlineData("""{ "calculations": { "a": { "expression": 1 } } } xyz""")]
    [InlineData("""{ "calculations": { "a": { "expression": 1 } """)]
    [InlineData("")]
    public async Task AFileWithoutCalculationsToFindIsLeftToAPerson(string calculations)
    {
        var run = await Run(calculations);

        Assert.Equal(calculations, run.Text(Model));
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
        Assert.Contains(run.Findings, finding => finding.Kind == FindingKind.Manual);
    }

    [Fact]
    public async Task KeepsTheByteOrderMarkAndWritesEveryModel()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/models/first.calculation.json",
                [.. Encoding.UTF8.Preamble, .. """{"calculations":{"a":{"expression":1}}}"""u8]
            )
            .WithFile("App/models/second.calculation.json", """{"calculations":{"b":{"expression":2}}}""");

        var run = await UpgradeRun.Of(app, new CalculationLists());

        Assert.Equal(
            [.. Encoding.UTF8.Preamble, .. """{"calculations":[{"field": "a","expression":1}]}"""u8],
            (
                run.Result.Find(AppPath.Parse("App/models/first.calculation.json"))
                ?? throw new InvalidOperationException()
            ).Content.Bytes.ToArray()
        );
        Assert.Equal(
            """{"calculations":[{"field": "b","expression":2}]}""",
            run.Text("App/models/second.calculation.json")
        );
        Assert.Equal(2, run.Step(Id).Findings.Count);
    }

    [Theory]
    [InlineData("App/models/sub/model.calculation.json")]
    [InlineData("App/models/.calculation.json")]
    [InlineData("App/models/model.Calculation.json")]
    [InlineData("App/model.calculation.json")]
    public async Task LeavesFilesTheAppDoesNotRead(string path)
    {
        var content = """{"calculations":{"a":{"expression":1}}}""";

        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(path, content), new CalculationLists());

        Assert.Equal(content, run.Text(path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task TheCheckSaysWhichCalculationTheVersionOfItsFileCannotRead()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/models/a.calculation.json", """{"calculations":{"a":{"expression":1},"b":{}}}""")
            .WithFile(
                "App/models/b.calculation.json",
                """{"calculations":[{"field":"a","expression":1},{"expression":1}]}"""
            );

        var step = (await UpgradeRun.Of(app, new Calculations())).Step("app.calculations");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(
            ["/calculations/b/expression", "/calculations/1/field"],
            step.Findings.Select(finding => finding.Evidence[0].Symbol)
        );
        Assert.All(step.Findings, finding => Assert.Equal("file.unreadablePart", finding.Code));
    }

    [Fact]
    public async Task TheCheckHasNothingToSayAboutCalculationsTheirVersionReads()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/models/a.calculation.json", """{"calculations":{"a":{"expression":1}}}""")
            .WithFile("App/models/b.calculation.json", """{"calculations":[{"field":"a","expression":1}]}""")
            .WithFile("App/models/c.calculation.json", """{"$schema":"x"}""");

        Assert.Empty((await UpgradeRun.Of(app, new Calculations())).Step("app.calculations").Findings);
    }

    [Fact]
    public async Task AnAppWithoutModelsFolderHasNothingToSay()
    {
        var app = TestApp.Empty().WithFile(AppPaths.Metadata, "{}");

        var run = await UpgradeRun.Of(app, new CalculationLists());

        Assert.Empty(run.Step(Id).Findings);
    }
}
