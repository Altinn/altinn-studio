using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.TestPage;

namespace Studioctl.Tests.Upgrade;

public sealed class ConditionalRenderingTests
{
    private const string Rules = "App/ui/form/RuleConfiguration.json";
    private const string Handler = "App/ui/form/RuleHandler.js";
    private const string Other = "App/ui/form/layouts/Other.json";

    private const string Functions = """
        var conditionalRuleHandlerObject = {
          isYes: function (obj) { return obj.value === 'yes'; },
          isOne: (obj) => obj.value == '1',
          isEmpty: (obj) => !obj.value,
          isLarge: (obj) => obj.amount > 5,
          today: function (obj) { return new Date(); },
        };
        """;

    private static TestApp App(string rules, string page, string handler = Functions) =>
        TestApp.Empty().WithFile(Rules, rules).WithFile(Handler, handler).WithFile(Page, page);

    // A page on which a person chooses yes or no for the field answer.
    private static string Choice(params string[] components) =>
        """{"data":{"layout":[{"id":"answer","type":"RadioButtons","dataModelBindings":{"simpleBinding":"model.answer"},"options":[{"value":"yes"},{"value":"no"}]}"""
        + string.Concat(components.Select(component => "," + component))
        + "]}}";

    // The app with a data model that says what kind of value each field holds.
    private static AppSnapshot Typed(TestApp app) =>
        UpgradeRun
            .Snapshot(
                app.WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
                    .WithFile(
                        AppPaths.Metadata,
                        """{"dataTypes":[{"id":"model","appLogic":{"classRef":"Altinn.App.Models.Form"}}]}"""
                    )
                    .WithFile(
                        "App/models/Form.cs",
                        """
                        using System.Text.Json.Serialization;

                        namespace Altinn.App.Models
                        {
                            public class Form
                            {
                                [JsonPropertyName("model")]
                                public Part? Part { get; set; }
                            }

                            public class Part
                            {
                                public decimal? amount { get; set; }
                                public string? answer { get; set; }
                            }
                        }
                        """
                    )
            )
            .Given(V8Code.Analysis, null);

    private static IEnumerable<string> Found(UpgradeRun run) =>
        run.Step("layouts.conditionalRendering")
            .Findings.Select(finding => $"{finding.Code} {finding.Evidence[0].Symbol}");

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AComponentInEachRowOfARepeatingGroupIsHiddenByTheFieldOfItsRow(bool partialModel, bool compiled)
    {
        var app = App(
                """{"data":{"conditionalRendering":{"perRow":{"selectedFunction":"isLarge","inputParams":{"amount":"Rows[{0}].Amount"},"selectedFields":{"a":"details[{0}]"},"repeatingGroup":{"groupId":"items"}}}}}""",
                """{"data":{"layout":[{"id":"items","type":"RepeatingGroup","children":["value","details"],"dataModelBindings":{"group":"Rows"}},{"id":"value","type":"Input","dataModelBindings":{"simpleBinding":"Rows.Amount"}},{"id":"details","type":"Paragraph"}]}}"""
            )
            .WithFile(
                "App/models/Form.cs",
                partialModel
                    ? "using System.Collections.Generic; namespace Local; public partial class Form { public List<Row> Rows {get;set;} }"
                    : "namespace Local; public class Form { public System.Collections.Generic.List<Row> Rows {get;set;} }"
            )
            .WithFile("App/models/Row.cs", "namespace Local; public class Row { public int Amount {get;set;} }");
        if (partialModel)
            app = app.WithFile(
                "App/models/Custom/Form.cs",
                "namespace Local; public partial class Form { public string Name {get;set;} }"
            );

        var run = await UpgradeRun.Of(LocalForm(app, compiled), new ConditionalRendering());

        Assert.Contains(
            ""","hidden":["greaterThan", ["plus", ["dataModel", "Rows.Amount"]], 5]""",
            run.Text(Page),
            StringComparison.Ordinal
        );
        Assert.Equal(["layouts.conditionalConverted perRow"], Found(run));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AQualifiedPropertyUsesTheNamedNamespaceForTheCondition(bool compiled)
    {
        var app = App(
                """{"data":{"conditionalRendering":{"hide":{"selectedFunction":"isYes","inputParams":{"value":"Address.Code"},"selectedFields":{"a":"details"}}}}}""",
                """{"data":{"layout":[{"id":"code","type":"Input","dataModelBindings":{"simpleBinding":"Address.Code"}},{"id":"details","type":"Paragraph"}]}}"""
            )
            .WithFile(
                "App/models/Form.cs",
                """
                namespace Local {
                    public class Form { public Shared.Address Address {get;set;} }
                    public class Address { public int Code {get;set;} }
                }
                namespace Shared { public class Address { public string Code {get;set;} } }
                """
            );

        var run = await UpgradeRun.Of(LocalForm(app, compiled), new ConditionalRendering());

        Assert.Contains(
            ""","hidden":["equals", ["dataModel", "Address.Code"], "yes"]""",
            run.Text(Page),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task AnUnknownQualifiedTypeLeavesTheConditionInPlace()
    {
        const string rules =
            """{"data":{"conditionalRendering":{"hide":{"selectedFunction":"isYes","inputParams":{"value":"Address.Code"},"selectedFields":{"a":"details"}}}}}""";
        const string page = """{"data":{"layout":[{"id":"details","type":"Paragraph"}]}}""";
        var app = App(rules, page)
            .WithFile(
                "App/models/Form.cs",
                """
                namespace Local;
                public class Form { public External.Address Address {get;set;} }
                public class Address { public int Code {get;set;} }
                """
            );

        var run = await UpgradeRun.Of(LocalForm(app, false), new ConditionalRendering());

        Assert.Equal(["layouts.conditionalFailed hide"], Found(run));
        Assert.Equal(page, run.Text(Page));
        Assert.Equal(rules, run.Text(Rules));
    }

    private static AppSnapshot LocalForm(TestApp app, bool compiled) =>
        UpgradeRun
            .Snapshot(
                app.WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
                    .WithFile(
                        AppPaths.Metadata,
                        """{"dataTypes":[{"id":"model","appLogic":{"classRef":"Local.Form"}}]}"""
                    )
            )
            .WithAnalysis(V8Code.Analysis, compiled ? TestProject.Referencing() : null);

    [Fact]
    public async Task ARuleBecomesWhenItsComponentsAreHiddenAndIsRemoved()
    {
        var app = App(
                """
                {
                  "data": {
                    "ruleConnection": { "sum": { "selectedFunction": "sum" } },
                    "conditionalRendering": {
                      // hides the details when the answer is yes
                      "hideDetails": {
                        "selectedFunction": "isYes",
                        "inputParams": { "value": "model.answer" },
                        "selectedAction": "Hide",
                        "selectedFields": { "a": "details", "b": "more" }
                      },
                      "showThanks": {
                        "selectedFunction": "isYes",
                        "inputParams": { "value": "model.answer" },
                        "selectedAction": "Show",
                        "selectedFields": { "a": "thanks" }
                      }
                    }
                  }
                }
                """,
                Choice(
                    """{"id":"details","type":"Paragraph"}""",
                    """{"id":"thanks","type":"Paragraph","hidden":false}"""
                )
            )
            .WithFile(Other, """{"data":{"layout":[{"id":"more","type":"Paragraph"}]}}""");

        var run = await UpgradeRun.Of(app, new ConditionalRendering());

        Assert.True(
            FormsRuleConfigurationDocument.TryParse(TextContent.From(run.Text(Rules)).Encode(), out var left, out _)
        );
        Assert.Empty(left.ConditionalRendering);
        Assert.Equal(["sum"], left.DataProcessing.Select(rule => rule.Id));
        Assert.Equal(
            Choice(
                """{"id":"details","type":"Paragraph","hidden":["equals", ["dataModel", "model.answer"], "yes"]}""",
                """{"id":"thanks","type":"Paragraph","hidden":["or", false, ["not", ["equals", ["dataModel", "model.answer"], "yes"]]]}"""
            ),
            run.Text(Page)
        );
        Assert.Equal(
            """{"data":{"layout":[{"id":"more","type":"Paragraph","hidden":["equals", ["dataModel", "model.answer"], "yes"]}]}}""",
            run.Text(Other)
        );
        Assert.Equal(StepStatus.Completed, run.Step("layouts.conditionalRendering").Status);
        Assert.Equal(
            ["layouts.conditionalConverted hideDetails", "layouts.conditionalConverted showThanks"],
            Found(run)
        );
        var converted = run.Step("layouts.conditionalRendering").Findings[0];
        Assert.Equal(
            "Wrote the rule 'hideDetails' in App/ui/form/RuleConfiguration.json as `hidden` on 'details', 'more', and removed the rule.",
            converted.Message
        );
        Assert.Equal(
            [
                new Evidence(AppPath.Parse(Rules), 6, "hideDetails"),
                new Evidence(AppPath.Parse(Page), 1, "details"),
                new Evidence(AppPath.Parse(Other), 1, "more"),
            ],
            converted.Evidence
        );
    }

    [Fact]
    public async Task RowPlaceholdersAreRemovedEvenWhenTheComponentsAreAtTheTopLevel()
    {
        var app = App(
            """
            {"data":{"conditionalRendering":{"perRow":{
              "selectedFunction":"isYes",
              "inputParams":{"value":"model.rows{0}.answer"},
              "selectedFields":{"a":"child{0}"},
              "repeatingGroup":{"groupId":"rows"}
            }}}}
            """,
            """{"data":{"layout":[{"id":"answer","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.rows.answer"},"options":[{"value":"yes"},{"value":"no"}]},{"id":"child","type":"Input"}]}}"""
        );

        var run = await UpgradeRun.Of(app, new ConditionalRendering());

        Assert.Contains(
            """{"id":"child","type":"Input","hidden":["equals", ["dataModel", "model.rows.answer"], "yes"]}""",
            run.Text(Page),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task AComponentThatMoreThanOneRuleHidesIsHiddenByAllOfThem()
    {
        var app = App(
            """
            {"data":{"conditionalRendering":{
              "first":{"selectedFunction":"isYes","inputParams":{"value":"model.answer"},"selectedFields":{"a":"details"}},
              "second":{"selectedFunction":"isYes","inputParams":{"value":"model.other"},"selectedFields":{"a":"details","b":"more"}}
            }}}
            """,
            Choice("""{"id":"details","type":"Paragraph"}""", """{"id":"more","type":"Paragraph"}""")
        );

        var run = await UpgradeRun.Of(app, new ConditionalRendering());

        Assert.Equal(
            Choice(
                """{"id":"details","type":"Paragraph","hidden":["or", ["equals", ["dataModel", "model.answer"], "yes"], ["equals", ["dataModel", "model.other"], "yes"]]}""",
                """{"id":"more","type":"Paragraph","hidden":["equals", ["dataModel", "model.other"], "yes"]}"""
            ),
            run.Text(Page)
        );
        Assert.Equal(["layouts.conditionalConverted first", "layouts.conditionalConverted second"], Found(run));
    }

    [Fact]
    public async Task AComponentThatAlreadySaysTheExpressionIsLeftAndTheRuleRemoved()
    {
        var page = Choice(
            """{"id":"details","type":"Paragraph","hidden":["or", true, ["equals", ["dataModel", "model.answer"], "yes"]]}"""
        );
        var app = App(
            """{"data":{"conditionalRendering":{"again":{"selectedFunction":"isYes","inputParams":{"value":"model.answer"},"selectedFields":{"a":"details"}}}}}""",
            page
        );

        var run = await UpgradeRun.Of(app, new ConditionalRendering());

        Assert.Equal(page, run.Text(Page));
        Assert.Equal("""{"data":{"conditionalRendering":{}}}""", run.Text(Rules));
        Assert.Equal(["layouts.conditionalConverted again"], Found(run));
    }

    [Fact]
    public async Task ARuleThatCannotBeConvertedIsLeftWithThePagesAsTheyAreAndTheOthersAreConverted()
    {
        const string rules = """
            {"data":{"conditionalRendering":{
              "missing":{"selectedFunction":"isYes","inputParams":{"value":"model.answer"},"selectedFields":{"a":"details","b":"gone"}},
              "date":{"selectedFunction":"today","selectedFields":{"a":"details"}},
              "unknown":{"selectedFunction":"absent","selectedFields":{"a":"details"}},
              "free":{"selectedFunction":"isOne","inputParams":{"value":"model.text"},"selectedFields":{"a":"details"}},
              "empty":{"selectedFunction":"isYes","selectedFields":{}},
              "works":{"selectedFunction":"isYes","inputParams":{"value":"model.answer"},"selectedFields":{"a":"other"}}
            }}}
            """;
        var app = App(
            rules,
            Choice(
                """{"id":"details","type":"Paragraph"}""",
                """{"id":"text","type":"Input","dataModelBindings":{"simpleBinding":"model.text"}}""",
                """{"id":"other","type":"Paragraph"}"""
            )
        );

        var run = await UpgradeRun.Of(app, new ConditionalRendering());

        Assert.Equal(
            Choice(
                """{"id":"details","type":"Paragraph","hidden":["equals", ["dataModel", "model.answer"], "yes"]}""",
                """{"id":"text","type":"Input","dataModelBindings":{"simpleBinding":"model.text"}}""",
                """{"id":"other","type":"Paragraph","hidden":["equals", ["dataModel", "model.answer"], "yes"]}"""
            ),
            run.Text(Page)
        );
        Assert.Equal(
            """
            {"data":{"conditionalRendering":{
              "date":{"selectedFunction":"today","selectedFields":{"a":"details"}},
              "unknown":{"selectedFunction":"absent","selectedFields":{"a":"details"}},
              "free":{"selectedFunction":"isOne","inputParams":{"value":"model.text"},"selectedFields":{"a":"details"}}
            }}}
            """,
            run.Text(Rules)
        );
        var step = run.Step("layouts.conditionalRendering");
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(
            [
                "layouts.conditionalConverted missing",
                "layouts.conditionalAbsent missing",
                "layouts.conditionalFailed date",
                "layouts.conditionalFailed unknown",
                "layouts.conditionalFailed free",
                "layouts.conditionalNothing empty",
                "layouts.conditionalConverted works",
            ],
            Found(run)
        );
        Assert.Equal(
            "Wrote the rule 'missing' in App/ui/form/RuleConfiguration.json as `hidden` on 'details', and removed "
                + "the rule.",
            step.Findings[0].Message
        );
        Assert.Equal(
            "The rule 'missing' in App/ui/form/RuleConfiguration.json also hides or shows 'gone', which no page of "
                + "the layout set has. The rule did nothing to them, and the upgrade removed them from it.",
            step.Findings[1].Message
        );
        Assert.Equal(
            "The rule 'empty' in App/ui/form/RuleConfiguration.json hides or shows no component, so it did nothing. "
                + "The upgrade removed it.",
            step.Findings[5].Message
        );
        Assert.Contains("'absent' not found in RuleHandler.js", step.Findings[3].Message, StringComparison.Ordinal);
        Assert.Contains("bounded string values", step.Findings[4].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARuleThatHidesOnlyComponentsNoPageHasDidNothingAndIsRemoved()
    {
        var page = Choice("""{"id":"details","type":"Paragraph"}""");
        var app = App(
            """{"data":{"conditionalRendering":{"stale":{"selectedFunction":"isYes","inputParams":{"value":"model.answer"},"selectedFields":{"a":"gone","b":"also-gone"}}}}}""",
            page
        );

        var run = await UpgradeRun.Of(app, new ConditionalRendering());

        Assert.Equal(page, run.Text(Page));
        Assert.Equal("""{"data":{"conditionalRendering":{}}}""", run.Text(Rules));
        var step = run.Step("layouts.conditionalRendering");
        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal((FindingKind.Warning, "layouts.conditionalNothing"), (finding.Kind, finding.Code));
        Assert.Equal(
            "The rule 'stale' in App/ui/form/RuleConfiguration.json hides or shows only 'gone', 'also-gone', which no "
                + "page of the layout set has, so it did nothing. The upgrade removed it.",
            finding.Message
        );
    }

    [Theory]
    [InlineData("""{"id":"gone","type":5}""")]
    [InlineData("""{"id":5,"type":"Paragraph"}""")]
    public async Task AComponentAPageHasButTheUpgradeCannotReadIsLeftInTheRuleForAPerson(string unreadable)
    {
        const string rules =
            """{"data":{"conditionalRendering":{"hide":{"selectedFunction":"isYes","inputParams":{"value":"model.answer"},"selectedFields":{"a":"details","b":"gone"}}}}}""";
        var app = App(rules, Choice("""{"id":"details","type":"Paragraph"}""", unreadable));

        var run = await UpgradeRun.Of(app, new ConditionalRendering());

        Assert.Equal(
            """{"data":{"conditionalRendering":{"hide":{"selectedFunction":"isYes","inputParams":{"value":"model.answer"},"selectedFields":{"b":"gone"}}}}}""",
            run.Text(Rules)
        );
        var step = run.Step("layouts.conditionalRendering");
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(["layouts.conditionalConverted hide", "layouts.conditionalTargets hide"], Found(run));
        Assert.Equal(
            "The rule 'hide' in App/ui/form/RuleConfiguration.json hides or shows 'gone', which are not among the "
                + "components of the layout set that can be read. Write when the components are hidden as `hidden` on "
                + "them, and remove the rule.",
            step.Findings[1].Message
        );
    }

    [Theory]
    [InlineData(null, "has no RuleHandler.js")]
    [InlineData("var conditionalRuleHandlerObject = {", "cannot be read as JavaScript")]
    public async Task WithoutHandlerFunctionsEveryRuleIsLeft(string? handler, string why)
    {
        var page = Choice("""{"id":"details","type":"Paragraph"}""");
        var app = TestApp
            .Empty()
            .WithFile(
                Rules,
                """{"data":{"conditionalRendering":{"hide":{"selectedFunction":"isYes","inputParams":{"value":"model.answer"},"selectedFields":{"a":"details"}}}}}"""
            )
            .WithFile(Page, page);
        if (handler is not null)
            app = app.WithFile(Handler, handler);

        var run = await UpgradeRun.Of(app, new ConditionalRendering());

        Assert.Equal(page, run.Text(Page));
        var finding = Assert.Single(run.Step("layouts.conditionalRendering").Findings);
        Assert.Equal("layouts.conditionalHandler", finding.Code);
        Assert.Contains(why, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheDataModelSaysWhatKindOfValueAFieldHolds()
    {
        const string rules =
            """{"data":{"conditionalRendering":{"large":{"selectedFunction":"isLarge","inputParams":{"amount":"model.amount"},"selectedFields":{"a":"details"}}}}}""";
        const string page = """{"data":{"layout":[{"id":"details","type":"Paragraph"}]}}""";

        var typed = await UpgradeRun.Of(Typed(App(rules, page)), new ConditionalRendering());
        var untyped = await UpgradeRun.Of(App(rules, page), new ConditionalRendering());

        Assert.Equal(
            """{"data":{"layout":[{"id":"details","type":"Paragraph","hidden":["greaterThan", ["plus", ["dataModel", "model.amount"]], 5]}]}}""",
            typed.Text(Page)
        );
        Assert.Equal(page, untyped.Text(Page));
        Assert.Equal(["layouts.conditionalFailed large"], Found(untyped));
    }

    [Theory]
    // A field a person can type anything into, or whose options cannot be resolved locally, can hold any text.
    [InlineData("""{"id":"other","type":"Input","dataModelBindings":{"simpleBinding":"model.answer"}}""", false)]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":"missing"}""",
        false
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"options":[{"value":"2"}]}""",
        true
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"options":[{"value":"2"}],"queryParameters":{"k":"v"}}""",
        true
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":"answers"}""",
        true
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":"answers","queryParameters":{}}""",
        true
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":"answers","queryParameters":{"k":"v"}}""",
        false
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":"answers","source":{"group":"g","label":"l","value":"v"}}""",
        false
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":"answers","mapping":{"a":"b"}}""",
        false
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":"answers","options":[{"value":"2"}]}""",
        false
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":"","options":[{"value":"2"}]}""",
        false
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":"broken"}""",
        false
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":"notalist"}""",
        false
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":"numeric"}""",
        false
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":"answers","queryParameters":{"region":["dataModel","region"]}}""",
        false
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"options":[{"value":"yes"},42]}""",
        false
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":"answers","queryParameters":null}""",
        true
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":"answers","queryParameters":[]}""",
        false
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":["dataModel","answers"]}""",
        false
    )]
    [InlineData(
        """{"id":"other","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":null,"options":{}}""",
        false
    )]
    [InlineData("""{"id":"other","type":"Custom","dataModelBindings":{"simpleBinding":"model.answer"}}""", false)]
    [InlineData("""{"id":"other","type":"Input","dataModelBindings":{"SimpleBinding":"model.answer"}}""", true)]
    [InlineData(
        """{"id":"other","type":"Input","dataModelBindings":{"simpleBinding":{"field":"model.answer","dataType":"Model"}}}""",
        true
    )]
    [InlineData(
        """{"id":"other","type":"Input","dataModelBindings":{"simpleBinding":{"field":"model.answer","dataType":"another"}}}""",
        true
    )]
    public async Task TheOptionsOfEveryComponentThatFillsInAFieldSayWhatTextsItHolds(string component, bool converted)
    {
        var app = App(
                """{"data":{"conditionalRendering":{"hide":{"selectedFunction":"isEmpty","inputParams":{"value":"model.answer"},"selectedFields":{"a":"details"}}}}}""",
                Choice("""{"id":"details","type":"Paragraph"}""", component)
            )
            .WithFile("App/options/answers.json", """[{"label":"Two","value":"2"}]""")
            .WithFile("App/options/broken.json", "[{")
            .WithFile("App/options/notalist.json", """{"value":"2"}""")
            .WithFile("App/options/numeric.json", """[{"label":"Two","value":2}]""");

        var run = await UpgradeRun.Of(Typed(app), new ConditionalRendering());

        Assert.Equal([converted ? "layouts.conditionalConverted hide" : "layouts.conditionalFailed hide"], Found(run));
    }

    [Fact]
    public async Task AnUnreadableUnreferencedOptionFileDoesNotBlockTheMigration()
    {
        var app = App(
                """{"data":{"conditionalRendering":{"hide":{"selectedFunction":"isEmpty","inputParams":{"value":"model.answer"},"selectedFields":{"a":"details"}}}}}""",
                """{"data":{"layout":[{"id":"answer","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":"answers"},{"id":"details","type":"Paragraph"}]}}"""
            )
            .WithFile("App/options/answers.json", """[{"label":"Yes","value":"yes"},{"label":"No","value":"no"}]""")
            .WithFile("App/options/unused.json", "not json at all");

        var run = await UpgradeRun.Of(Typed(app), new ConditionalRendering());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.conditionalRendering").Status);
        Assert.Equal(["layouts.conditionalConverted hide"], Found(run));
    }

    [Fact]
    public async Task ARuleThatCannotBeReadIsLeftForTheCheck()
    {
        var app = App(
            """{"data":{"conditionalRendering":{"bad":{"selectedFunction":7},"good":{"selectedFunction":"isYes","inputParams":{"value":"model.answer"},"selectedFields":{"a":"details"}}}}}""",
            Choice("""{"id":"details","type":"Paragraph"}""")
        );

        var run = await UpgradeRun.Of(app, new RuleConfigurations(), new ConditionalRendering());

        Assert.Equal("""{"data":{"conditionalRendering":{"bad":{"selectedFunction":7}}}}""", run.Text(Rules));
        Assert.Equal(["layouts.conditionalConverted good"], Found(run));
        var check = Assert.Single(run.Step("layouts.ruleConfigurations").Findings);
        Assert.Equal("file.unreadablePart", check.Code);
        Assert.Contains("/data/conditionalRendering/bad/selectedFunction", check.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAppWithoutRulesIsLeftWithoutAWord()
    {
        var app = TestApp
            .Empty()
            .WithFile(Rules, """{"data":{"ruleConnection":{"sum":{}},"conditionalRendering":{}}}""")
            .WithFile(Page, Choice());

        var run = await UpgradeRun.Of(app, new ConditionalRendering());

        Assert.Empty(run.Step("layouts.conditionalRendering").Findings);
        Assert.Empty(run.Step("layouts.conditionalRendering").ChangedFiles);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("nested/list")]
    [InlineData(@"nested\list")]
    public async Task OnlyStandaloneOptionIdsIdentifyOptionFiles(string optionsId)
    {
        var encoded = System.Text.Json.JsonSerializer.Serialize(optionsId);
        var app = App(
                """{"data":{"conditionalRendering":{"hide":{"selectedFunction":"isEmpty","inputParams":{"value":"model.answer"},"selectedFields":{"a":"details"}}}}}""",
                $$$"""{"data":{"layout":[{"id":"answer","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.answer"},"optionsId":{{{encoded}}}},{"id":"details","type":"Paragraph"}]}}"""
            )
            .WithFile("App/options/..json", """[{"value":"yes"}]""")
            .WithFile("App/options/...json", """[{"value":"yes"}]""")
            .WithFile("App/options/nested/list.json", """[{"value":"yes"}]""");

        var run = await UpgradeRun.Of(Typed(app), new ConditionalRendering());

        Assert.Equal(["layouts.conditionalFailed hide"], Found(run));
    }

    [Fact]
    public async Task SchemaIsNotReadForEnumTypesAndCSharpTypesAreKept()
    {
        const string rules = """
            {"data":{"conditionalRendering":{
              "enumRule":{"selectedFunction":"isLarge","inputParams":{"amount":"status"},"selectedFields":{"a":"first"}},
              "textAsNum":{"selectedFunction":"isLarge","inputParams":{"amount":"text"},"selectedFields":{"a":"second"}},
              "textAsString":{"selectedFunction":"isYes","inputParams":{"value":"text"},"selectedFields":{"a":"third"}}
            }}}
            """;
        var app = TestApp
            .Empty()
            .WithFile(Rules, rules)
            .WithFile(Handler, Functions)
            .WithFile(
                Page,
                """{"data":{"layout":[{"id":"first","type":"Paragraph"},{"id":"second","type":"Paragraph"},{"id":"third","type":"Paragraph"}]}}"""
            )
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","appLogic":{"classRef":"Models.Model"}}]}""")
            .WithFile(
                "App/models/Model.cs",
                "namespace Models { public enum Status { None, Submitted } public class Model { public Status status { get; set; } public string? text { get; set; } } }"
            )
            .WithFile(
                "App/models/model.schema.json",
                """{"type":"object","properties":{"status":{"type":"integer"},"text":{"type":"number"}}}"""
            );

        var run = await UpgradeRun.Of(V8App.WithoutProject(app), new ConditionalRendering());

        Assert.Equal(
            [
                "layouts.conditionalFailed enumRule",
                "layouts.conditionalFailed textAsNum",
                "layouts.conditionalConverted textAsString",
            ],
            Found(run)
        );
    }

    [Fact]
    public async Task ConditionsSeeOriginalMappingBeforeDeprecatedPropertiesRemovesIt()
    {
        var app = App(
                """
                {"data":{"conditionalRendering":{
                  "mapped":{"selectedFunction":"isEmpty","inputParams":{"value":"mappedField"},"selectedFields":{"a":"first"}},
                  "emptyQuery":{"selectedFunction":"isEmpty","inputParams":{"value":"otherField"},"selectedFields":{"a":"second"}}
                }}}
                """,
                """
                {"data":{"layout":[
                  {"id":"x","type":"Dropdown","dataModelBindings":{"simpleBinding":"mappedField"},"mapping":{},"optionsId":"answers"},
                  {"id":"y","type":"Dropdown","dataModelBindings":{"simpleBinding":"otherField"},"optionsId":"answers","queryParameters":{}},
                  {"id":"first","type":"Paragraph"},
                  {"id":"second","type":"Paragraph"}
                ]}}
                """
            )
            .WithFile("App/options/answers.json", """[{"value":"1"},{"value":"2"}]""")
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile(
                AppPaths.Metadata,
                """{"dataTypes":[{"id":"model","appLogic":{"classRef":"Altinn.App.Models.Form"}}]}"""
            )
            .WithFile(
                "App/models/Form.cs",
                "namespace Altinn.App.Models { public class Form { public string? mappedField { get; set; } public string? otherField { get; set; } } }"
            );

        var run = await UpgradeRun.Of(
            V8App.WithoutProject(app),
            new DeprecatedLayoutProperties(),
            new ConditionalRendering()
        );

        Assert.Equal(["layouts.conditionalFailed mapped", "layouts.conditionalConverted emptyQuery"], Found(run));
    }

    [Fact]
    public async Task RepeatedRowBindingsAcrossPagesUseOnlyTheSelectedModel()
    {
        const string rules =
            """{"data":{"conditionalRendering":{"hide":{"selectedFunction":"isEmpty","inputParams":{"value":"model.rows[{0}].answer"},"selectedFields":{"a":"details"}}}}}""";
        const string firstPage = """
            {"data":{"layout":[
              {"id":"a","type":"Dropdown","dataModelBindings":{"simpleBinding":"model.rows[0].answer"},"options":[{"value":"1"}]},
              {"id":"b","type":"RadioButtons","dataModelBindings":{"simpleBinding":{"field":"model.rows[{1}].answer","dataType":"model"}},"options":[{"value":"2"}]},
              {"id":"c","type":"Input","dataModelBindings":{"simpleBinding":{"field":"model.rows.answer","dataType":"other"}}},
              {"id":"details","type":"Paragraph"}
            ]}}
            """;
        var model = """
            using System.Collections.Generic;
            namespace Altinn.App.Models
            {
                public class Form { public Part? model { get; set; } }
                public class Part { public List<Row>? rows { get; set; } }
                public class Row { public string? answer { get; set; } }
            }
            """;
        var baseApp = App(rules, firstPage)
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile(
                AppPaths.Metadata,
                """{"dataTypes":[{"id":"model","appLogic":{"classRef":"Altinn.App.Models.Form"}}]}"""
            )
            .WithFile("App/models/Form.cs", model);

        var bounded = await UpgradeRun.Of(V8App.WithoutProject(baseApp), new ConditionalRendering());
        Assert.Equal(["layouts.conditionalConverted hide"], Found(bounded));

        var unbounded = await UpgradeRun.Of(
            UpgradeRun
                .Snapshot(
                    baseApp.WithFile(
                        Other,
                        """{"data":{"layout":[{"id":"free","type":"Input","dataModelBindings":{"simpleBinding":"model.rows[2].answer"}}]}}"""
                    )
                )
                .Given(V8Code.Analysis, null),
            new ConditionalRendering()
        );
        Assert.Equal(["layouts.conditionalFailed hide"], Found(unbounded));
    }

    [Fact]
    public async Task UnconvertibleRuleWithMissingAndExistingTargetsIsReportedOnceAndWritesNoMarker()
    {
        const string page1 = """{"data":{"layout":[{"id":"a","type":"Input","hidden":true}]}}""";
        const string page2 = """{"data":{"layout":[{"id":"b","type":"Input"}]}}""";
        const string rules = """
            {"data":{"conditionalRendering":{
              "one":{"selectedFunction":"today","selectedFields":{"first":"a[{0}]","missing":"gone","second":"b"}},
              "two":{"selectedFunction":"today","selectedFields":{"first":"a"}}
            }}}
            """;
        var app = App(rules, page1).WithFile(Other, page2);

        var run = await UpgradeRun.Of(app, new ConditionalRendering());

        Assert.Equal(StepStatus.Manual, run.Step("layouts.conditionalRendering").Status);
        Assert.Equal(["layouts.conditionalFailed one", "layouts.conditionalFailed two"], Found(run));
        Assert.Equal(page1, run.Text(Page));
        Assert.Equal(page2, run.Text(Other));
        Assert.Equal(rules, run.Text(Rules));
    }

    [Fact]
    public async Task FailedRuleConversionKeepsOtherLayoutChangesFormattingAndBlocksTaskFolders()
    {
        var layout =
            """
                {
                  "data": {
                    // Keep the app developer's explanation: æøå
                    "layout": [
                      { "id": "target", "type": "Header" },
                      { "id": "navigation", "type": "NavigationButtons", "showBackButton": true },
                      { "id": "organization", "type": "OrganisationLookup", "dataModelBindings": { "organisation_lookup_orgnr": "Party.OrgNumber" } },
                      { "id": "payment", "type": "PaymentDetails", "mapping": { "Order.Total": "total" } },
                      { "id": "start", "type": "Button", "mode": "instantiate", "mapping": { "Party.Name": "name" } }
                    ]
                  }
                }
                """.Replace("\n", "\r\n", StringComparison.Ordinal) + "\r\n";
        byte[] layoutBytes = [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(layout)];
        const string rules =
            """{"data":{"conditionalRendering":{"legacy-rule":{"selectedFunction":"today","inputParams":{"value":"Model.Value"},"selectedAction":"Hide","selectedFields":{"target":"target"}}}}}""";
        const string layoutSets = """{"sets":[{"id":"form","dataType":"model","tasks":["Task_2"]}]}""";
        var app = TestApp
            .Empty()
            .WithFile(Page, layoutBytes)
            .WithFile(Rules, rules)
            .WithFile(Handler, Functions)
            .WithFile(AppPaths.LayoutSets, layoutSets)
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model"}]}""");

        var run = await UpgradeRun.Of(
            V8App.WithoutProject(app),
            V8App.ThroughTaskFolders([new Headings(), new BackButtons()], new RuleFiles())
        );

        var bytes = run.Bytes(Page);
        Assert.True(bytes.AsSpan().StartsWith("\uFEFF"u8));
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain("\n", text.Replace("\r\n", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.EndsWith("\r\n", text, StringComparison.Ordinal);
        Assert.Contains("\"type\": \"Heading\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("showBackButton", text, StringComparison.Ordinal);
        Assert.Contains("\"type\": \"OrganizationLookup\"", text, StringComparison.Ordinal);
        Assert.Contains("\"orgnr\": \"Party.OrgNumber\"", text, StringComparison.Ordinal);
        Assert.Contains("\"refetchDependencies\"", text, StringComparison.Ordinal);
        Assert.Contains("\"type\": \"InstantiationButton\"", text, StringComparison.Ordinal);
        Assert.Contains("// Keep the app developer's explanation: æøå", text, StringComparison.Ordinal);
        Assert.DoesNotContain("MANUAL_CONVERSION_REQUIRED", text, StringComparison.Ordinal);
        Assert.Equal(rules, run.Text(Rules));
        Assert.Equal(Functions, run.Text(Handler));
        Assert.Equal(layoutSets, run.Text(AppPaths.LayoutSets));
        Assert.False(run.Has("App/ui/Task_2/layouts/Start.json"));
        Assert.Equal(StepStatus.Manual, run.Step("layouts.conditionalRendering").Status);
        Assert.Equal(StepStatus.Blocked, run.Step("layouts.tasks").Status);
    }

    [Fact]
    public async Task DuplicatePropertyOnOneComponentDoesNotBlockConvertingRulesForOtherComponents()
    {
        var app = App(
            """{"data":{"conditionalRendering":{"hide":{"selectedFunction":"isYes","inputParams":{"value":"model.answer"},"selectedFields":{"a":"good"}}}}}""",
            """{"data":{"layout":[{"id":"bad","type":"Header","type":"Input"},{"id":"good","type":"Paragraph"}]}}"""
        );

        var run = await UpgradeRun.Of(app, new LayoutComponents(), new ConditionalRendering());

        Assert.Equal(StepStatus.Manual, run.Step("layouts.components").Status);
        Assert.Equal(StepStatus.Completed, run.Step("layouts.conditionalRendering").Status);
        Assert.Equal(["layouts.conditionalConverted hide"], Found(run));
        Assert.Contains(
            """{"id":"good","type":"Paragraph","hidden":["equals", ["dataModel", "model.answer"], "yes"]}""",
            run.Text(Page),
            StringComparison.Ordinal
        );
    }
}
