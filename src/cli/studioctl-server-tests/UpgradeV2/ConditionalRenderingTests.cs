using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class ConditionalRenderingTests
{
    private const string Rules = "App/ui/form/RuleConfiguration.json";
    private const string Handler = "App/ui/form/RuleHandler.js";
    private const string Page = "App/ui/form/layouts/Start.json";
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
            .Given(V8Project.Value, null);

    private static IEnumerable<string> Found(UpgradeRun run) =>
        run.Step("layouts.conditionalRendering")
            .Findings.Select(finding => $"{finding.Code} {finding.Evidence[0].Symbol}");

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

        Assert.True(FormsRuleConfigurationDocument.TryParse(TextContent.From(run.Text(Rules)), out var left, out _));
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
    public async Task AComponentInEachRowOfARepeatingGroupIsHiddenByTheFieldOfItsRow()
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
            rules
                .Replace(""""a":"details","b":"gone"""", """"b":"gone"""", StringComparison.Ordinal)
                .Replace(
                    """
                      "empty":{"selectedFunction":"isYes","selectedFields":{}},
                      "works":{"selectedFunction":"isYes","inputParams":{"value":"model.answer"},"selectedFields":{"a":"other"}}
                    """,
                    """
                      "empty":{"selectedFunction":"isYes","selectedFields":{}}
                    """,
                    StringComparison.Ordinal
                ),
            run.Text(Rules)
        );
        var step = run.Step("layouts.conditionalRendering");
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(
            [
                "layouts.conditionalConverted missing",
                "layouts.conditionalTargets missing",
                "layouts.conditionalFailed date",
                "layouts.conditionalFailed unknown",
                "layouts.conditionalFailed free",
                "layouts.conditionalEmpty empty",
                "layouts.conditionalConverted works",
            ],
            Found(run)
        );
        Assert.Equal(
            "Wrote the rule 'missing' in App/ui/form/RuleConfiguration.json as `hidden` on 'details', and removed "
                + "them from the rule.",
            step.Findings[0].Message
        );
        Assert.Equal(
            "The rule 'missing' in App/ui/form/RuleConfiguration.json hides or shows 'gone', which no page of the "
                + "layout set has that can be read. Write when the components are hidden as `hidden` on them, and "
                + "remove the rule.",
            step.Findings[1].Message
        );
        Assert.Contains("'absent' not found in RuleHandler.js", step.Findings[3].Message, StringComparison.Ordinal);
        Assert.Contains("bounded string values", step.Findings[4].Message, StringComparison.Ordinal);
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
}
