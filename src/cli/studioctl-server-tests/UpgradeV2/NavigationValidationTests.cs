using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class NavigationValidationTests
{
    private const string Id = "app.navigationValidation";
    private const string CurrentAll = """{"page":"current","show":["All"]}""";
    private const string PreviousAll = """{"page":"currentAndPrevious","show":["All"]}""";
    private const string CurrentEmpty = """{"page":"current","show":[]}""";
    private const string CurrentRequired = """{"page":"current","show":["Required"]}""";

    private static string TaskSettingsJson(string? validation = null, string[]? order = null)
    {
        var pages = string.Join(",", (order ?? ["A", "B", "C"]).Select(p => $"\"{p}\""));
        return validation is null
            ? $$$"""{"pages":{"order":[{{{pages}}}]}}"""
            : $$$"""{"pages":{"order":[{{{pages}}}],"validationOnNavigation":{{{validation}}}}}""";
    }

    private static string LayoutJson(string component, string? validation = null, bool hidden = false)
    {
        var parts = new List<string>();
        if (hidden)
            parts.Add("\"hidden\":true");
        if (validation is not null)
            parts.Add("\"validationOnNavigation\":" + validation);
        parts.Add("\"layout\":[" + component + "]");
        return "{\"data\":{" + string.Join(",", parts) + "}}";
    }

    private static string NavigationComponent(
        string config,
        string property = "validateOnNext",
        string type = "NavigationButtons",
        string extra = ""
    ) =>
        $$$"""{"id":"navigation","type":"{{{type}}}","{{{property}}}":{{{config}}}{{{(extra.Length > 0 ? "," + extra : "")}}}}""";

    [Theory]
    [InlineData("page")]
    [InlineData("task")]
    [InlineData("app")]
    [InlineData("legacy-app")]
    public async Task ChangedValidationReportsManualFindingWithLocationAndEffectAndKeepsAllFiles(string level)
    {
        var app = TestApp
            .Empty()
            .WithFile("App/ui/Task_1/Settings.json", TaskSettingsJson(level == "task" ? CurrentRequired : null))
            .WithFile(
                "App/ui/Task_1/layouts/B.json",
                LayoutJson(NavigationComponent(CurrentAll), level == "page" ? CurrentRequired : null)
            );
        if (level == "app")
            app = app.WithFile("App/ui/Settings.json", $$$"""{"validationOnNavigation":{{{CurrentRequired}}}}""");
        if (level == "legacy-app")
            app = app.WithFile(
                "App/ui/layout-sets.json",
                $$$"""{"sets":[],"uiSettings":{"validationOnNavigation":{{{CurrentRequired}}}}}"""
            );

        var run = await UpgradeRun.Of(app, new NavigationValidation());

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Empty(step.ChangedFiles);
        var finding = Assert.Single(step.Findings);
        Assert.Equal("layouts.navigationOverride", finding.Code);
        Assert.Equal(FindingKind.Manual, finding.Kind);
        Assert.Contains("App/ui/Task_1/layouts/B.json", finding.Message, StringComparison.Ordinal);
        Assert.Contains("component 'navigation'", finding.Message, StringComparison.Ordinal);
        Assert.Contains("validateOnNext", finding.Message, StringComparison.Ordinal);
        Assert.Contains(
            "also check validation errors other than missing required values",
            finding.Message,
            StringComparison.Ordinal
        );
        var inheritedFile = level switch
        {
            "page" => "App/ui/Task_1/layouts/B.json",
            "task" => "App/ui/Task_1/Settings.json",
            "app" => "App/ui/Settings.json",
            _ => "App/ui/layout-sets.json",
        };
        Assert.Contains($"validation in {inheritedFile} in v9", finding.Message, StringComparison.Ordinal);
        Assert.Contains("Forward navigation will", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("instead of", finding.Message, StringComparison.Ordinal);
        Assert.EndsWith("Settings unchanged.", finding.Message, StringComparison.Ordinal);
        Assert.Equal(
            [("App/ui/Task_1/layouts/B.json", "validateOnNext"), (inheritedFile, "validationOnNavigation")],
            finding.Evidence.Select(e => (e.Path.Value, e.Symbol))
        );
    }

    [Theory]
    [InlineData(CurrentAll)]
    [InlineData("""{"show":["CustomBackend","All","All"]}""")]
    [InlineData(
        """{"page":"current","show":["Required","Invalid","Schema","Component","Expression","CustomBackend"]}"""
    )]
    public async Task EquivalentCategoriesAndDefaultPageAreSilent(string config)
    {
        var app = TestApp
            .Empty()
            .WithFile("App/ui/Task_1/Settings.json", TaskSettingsJson(CurrentAll))
            .WithFile("App/ui/Task_1/layouts/B.json", LayoutJson(NavigationComponent(config)));

        var run = await UpgradeRun.Of(app, new NavigationValidation());

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Empty(run.Findings);
    }

    [Fact]
    public async Task CurrentAndPreviousOnFirstPagePerformsTheSameChecksAndIsSilent()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/ui/Task_1/Settings.json", TaskSettingsJson(CurrentAll))
            .WithFile("App/ui/Task_1/layouts/A.json", LayoutJson(NavigationComponent(PreviousAll)));

        var run = await UpgradeRun.Of(app, new NavigationValidation());

        Assert.Empty(run.Findings);
    }

    [Theory]
    [InlineData("all", "current")]
    [InlineData("currentAndPrevious", "current")]
    [InlineData("current", "currentAndPrevious")]
    public async Task EmptyValidationListsStillCheckImmediatelyShownErrorsOnSelectedPages(
        string inheritedScope,
        string componentScope
    )
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/ui/Task_1/Settings.json",
                TaskSettingsJson($$$"""{"page":"{{{inheritedScope}}}","show":[]}""")
            )
            .WithFile(
                "App/ui/Task_1/layouts/B.json",
                LayoutJson(NavigationComponent($$$"""{"page":"{{{componentScope}}}","show":[]}"""))
            );

        var run = await UpgradeRun.Of(app, new NavigationValidation());

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Contains(
            "Forward navigation will validate",
            Assert.Single(step.Findings).Message,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("B", CurrentEmpty)]
    [InlineData("B", """{"show":[]}""")]
    [InlineData("A", """{"page":"currentAndPrevious","show":[]}""")]
    public async Task EmptyValidationListsWithEquivalentPageScopesAreSilent(string page, string config)
    {
        var app = TestApp
            .Empty()
            .WithFile("App/ui/Task_1/Settings.json", TaskSettingsJson(CurrentEmpty))
            .WithFile($"App/ui/Task_1/layouts/{page}.json", LayoutJson(NavigationComponent(config)));

        var run = await UpgradeRun.Of(app, new NavigationValidation());

        Assert.Empty(run.Findings);
    }

    [Fact]
    public async Task MoreSpecificInheritedSettingsDetermineTheComparison()
    {
        var taskWins = TestApp
            .Empty()
            .WithFile("App/ui/Settings.json", $$$"""{"validationOnNavigation":{{{CurrentRequired}}}}""")
            .WithFile("App/ui/Task_1/Settings.json", TaskSettingsJson(CurrentAll))
            .WithFile("App/ui/Task_1/layouts/B.json", LayoutJson(NavigationComponent(CurrentAll)));
        Assert.Empty((await UpgradeRun.Of(taskWins, new NavigationValidation())).Findings);

        var pageWins = TestApp
            .Empty()
            .WithFile("App/ui/Task_1/Settings.json", TaskSettingsJson(CurrentRequired))
            .WithFile("App/ui/Task_1/layouts/B.json", LayoutJson(NavigationComponent(CurrentAll), CurrentAll));
        Assert.Empty((await UpgradeRun.Of(pageWins, new NavigationValidation())).Findings);
    }

    [Fact]
    public async Task OtherFoldersAndPagesDoNotCreateAnOverlap()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/ui/other/Settings.json", TaskSettingsJson(CurrentRequired))
            .WithFile("App/ui/Task_1/Settings.json", TaskSettingsJson())
            .WithFile("App/ui/Task_1/layouts/B.json", LayoutJson(NavigationComponent(CurrentAll)))
            .WithFile(
                "App/ui/Task_1/layouts/C.json",
                LayoutJson("""{"id":"heading","type":"Heading"}""", CurrentRequired)
            );

        Assert.Empty((await UpgradeRun.Of(app, new NavigationValidation())).Findings);
    }

    [Theory]
    [InlineData("NavigationButtons", "validateOnNext")]
    [InlineData("NavigationBar", "validateOnForward")]
    public async Task NarrowerPageScopeExplainsThatEarlierPagesStopBeingChecked(string type, string property)
    {
        var app = TestApp
            .Empty()
            .WithFile("App/ui/Task_1/Settings.json", TaskSettingsJson(PreviousAll))
            .WithFile("App/ui/Task_1/layouts/B.json", LayoutJson(NavigationComponent(CurrentAll, property, type)));

        var run = await UpgradeRun.Of(app, new NavigationValidation());

        var message = Assert.Single(run.Step(Id).Findings).Message;
        Assert.Contains("validate this page instead of this page and earlier pages", message, StringComparison.Ordinal);
        Assert.Contains(property, message, StringComparison.Ordinal);
        Assert.DoesNotContain("also check", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MixedChangesExplainBothTheNewRequiredChecksAndNarrowerPageScope()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/ui/Task_1/Settings.json",
                TaskSettingsJson("""{"page":"currentAndPrevious","show":["AllExceptRequired"]}""")
            )
            .WithFile("App/ui/Task_1/layouts/B.json", LayoutJson(NavigationComponent(CurrentAll)));

        var message = Assert.Single((await UpgradeRun.Of(app, new NavigationValidation())).Findings).Message;
        Assert.Contains("validate this page instead of this page and earlier pages", message, StringComparison.Ordinal);
        Assert.Contains("also check missing required values", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("NavigationButtons", "validateOnPrevious")]
    [InlineData("NavigationBar", "validateOnBackward")]
    public async Task BackwardValidationIsComparedWithPreviouslyDisabledValidation(string type, string property)
    {
        var app = TestApp
            .Empty()
            .WithFile("App/ui/Task_1/Settings.json", TaskSettingsJson(CurrentAll))
            .WithFile("App/ui/Task_1/layouts/B.json", LayoutJson(NavigationComponent(CurrentAll, property, type)));

        var message = Assert.Single((await UpgradeRun.Of(app, new NavigationValidation())).Findings).Message;
        Assert.Contains("Backward navigation will now check", message, StringComparison.Ordinal);
        Assert.Contains(
            "Previously, this component allowed backward navigation without validation.",
            message,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("NavigationButtons", "validateOnPrevious", CurrentAll)]
    [InlineData("NavigationButtons", "validateOnPrevious", CurrentEmpty)]
    [InlineData("NavigationBar", "validateOnBackward", CurrentAll)]
    [InlineData("NavigationBar", "validateOnBackward", CurrentEmpty)]
    public async Task EmptyBackwardValidationCanStartBlockingOnImmediatelyShownErrors(
        string type,
        string property,
        string inherited
    )
    {
        var app = TestApp
            .Empty()
            .WithFile("App/ui/Task_1/Settings.json", TaskSettingsJson(inherited))
            .WithFile("App/ui/Task_1/layouts/B.json", LayoutJson(NavigationComponent(CurrentEmpty, property, type)));

        var run = await UpgradeRun.Of(app, new NavigationValidation());

        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        var message = Assert.Single(run.Step(Id).Findings).Message;
        Assert.Contains("component 'navigation', " + property, message, StringComparison.Ordinal);
        Assert.Contains(
            "Backward navigation will now check validation errors shown immediately on this page",
            message,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("A", "validateOnPrevious")]
    [InlineData("C", "validateOnNext")]
    [InlineData("PDF", "validateOnNext")]
    public async Task DirectionsWithNoDestinationAreSilent(string page, string property)
    {
        var app = TestApp
            .Empty()
            .WithFile("App/ui/Task_1/Settings.json", TaskSettingsJson(CurrentRequired))
            .WithFile($"App/ui/Task_1/layouts/{page}.json", LayoutJson(NavigationComponent(CurrentAll, property)));

        Assert.Empty((await UpgradeRun.Of(app, new NavigationValidation())).Findings);
    }

    [Fact]
    public async Task HiddenPageOrComponentOrBackButtonIsSilent()
    {
        var hiddenComponent = TestApp
            .Empty()
            .WithFile("App/ui/Task_1/Settings.json", TaskSettingsJson(CurrentRequired))
            .WithFile(
                "App/ui/Task_1/layouts/B.json",
                LayoutJson(NavigationComponent(CurrentAll, extra: "\"hidden\":true"))
            );
        Assert.Empty((await UpgradeRun.Of(hiddenComponent, new NavigationValidation())).Findings);

        var hiddenBack = TestApp
            .Empty()
            .WithFile("App/ui/Task_1/Settings.json", TaskSettingsJson(CurrentRequired))
            .WithFile(
                "App/ui/Task_1/layouts/B.json",
                LayoutJson(NavigationComponent(CurrentAll, "validateOnPrevious", extra: "\"showBackButton\":false"))
            );
        Assert.Empty((await UpgradeRun.Of(hiddenBack, new NavigationValidation())).Findings);

        var hiddenPage = TestApp
            .Empty()
            .WithFile("App/ui/Task_1/Settings.json", TaskSettingsJson(CurrentRequired))
            .WithFile(
                "App/ui/Task_1/layouts/B.json",
                LayoutJson(NavigationComponent(CurrentAll), CurrentRequired, hidden: true)
            );
        Assert.Empty((await UpgradeRun.Of(hiddenPage, new NavigationValidation())).Findings);
    }

    [Fact]
    public async Task GroupedPageOrderIsIncluded()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/ui/Task_1/Settings.json",
                $$$"""{"pages":{"groups":[{"order":["A","B","C"]}],"validationOnNavigation":{{{CurrentRequired}}}}}"""
            )
            .WithFile("App/ui/Task_1/layouts/B.json", LayoutJson(NavigationComponent(CurrentAll)));

        Assert.Single((await UpgradeRun.Of(app, new NavigationValidation())).Step(Id).Findings);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("[]")]
    public async Task UnreadableSettingsBlocksTheCheckAndRemainsUnchanged(string text)
    {
        var app = TestApp
            .Empty()
            .WithFile("App/ui/Task_1/Settings.json", text)
            .WithFile("App/ui/Task_1/layouts/B.json", LayoutJson(NavigationComponent(CurrentAll)));

        var run = await UpgradeRun.Of(app, new NavigationValidation());

        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
        Assert.Equal("file.unreadable", Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal(text, run.Text("App/ui/Task_1/Settings.json"));
    }

    [Theory]
    [InlineData("Unknown")]
    [InlineData("1")]
    public async Task UnknownValidationCategoriesRequireReview(string category)
    {
        var app = TestApp
            .Empty()
            .WithFile("App/ui/Task_1/Settings.json", TaskSettingsJson(CurrentAll))
            .WithFile(
                "App/ui/Task_1/layouts/B.json",
                LayoutJson(NavigationComponent($$$"""{"page":"current","show":["{{{category}}}"]}"""))
            );

        var run = await UpgradeRun.Of(app, new NavigationValidation());

        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("layouts.navigationInvalid", finding.Code);
        Assert.Contains("could not compare", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CommentsTrailingCommasAndBomAreAcceptedWithoutRewriting()
    {
        var settings =
            "\uFEFF{ /* comment */ \"pages\": { \"order\": [\"A\",\"B\",\"C\",], \"validationOnNavigation\": "
            + CurrentRequired
            + ", }, }";
        var layout = "\uFEFF{\"data\":{\"layout\":[" + NavigationComponent(CurrentAll) + ",],},}";
        var app = TestApp
            .Empty()
            .WithFile("App/ui/Task_1/Settings.json", settings)
            .WithFile("App/ui/Task_1/layouts/B.json", layout);

        var run = await UpgradeRun.Of(app, new NavigationValidation());

        Assert.Single(run.Step(Id).Findings);
        Assert.Empty(run.Step(Id).ChangedFiles);
    }

    [Fact]
    public async Task UnreadableLayoutBlocksTheCheck()
    {
        var app = TestApp.Empty().WithFile("App/ui/Task_1/layouts/B.json", "{not json");

        var run = await UpgradeRun.Of(app, new NavigationValidation());

        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
        Assert.Equal("file.unreadable", Assert.Single(run.Step("app.read").Findings).Code);
    }

    [Theory]
    [InlineData("nextPage", "ClientAction", CurrentAll, CurrentRequired, "Forward navigation will also check")]
    [InlineData("navigateToPage", "ClientAction", CurrentAll, CurrentRequired, "This action will also check")]
    [InlineData("closeSubform", "ClientAction", CurrentAll, CurrentRequired, "This action will also check")]
    [InlineData("save", "ServerAction", CurrentRequired, CurrentAll, "This action will no longer check")]
    [InlineData("previousPage", "ServerAction", CurrentAll, CurrentRequired, "This action will also check")]
    [InlineData("previousPage", "ClientAction", CurrentAll, CurrentAll, "Backward navigation will now check")]
    [InlineData("previousPage", "ClientAction", CurrentEmpty, CurrentAll, "validation errors shown immediately")]
    [InlineData("nextPage", "ClientAction", CurrentAll, CurrentAll, null)]
    [InlineData("save", "ServerAction", CurrentAll, CurrentAll, null)]
    [InlineData("nextPage", "ClientAction", CurrentAll, null, null)]
    public async Task CustomButtonReportsOnlyChangedLayoutActionValidation(
        string id,
        string type,
        string validation,
        string? inherited,
        string? expectedEffect
    )
    {
        var component = $$$"""
            {
              "id": "custom",
              "type": "CustomButton",
              "actions": [
                { "id": "save", "type": "ServerAction" },
                { "id": "{{{id}}}", "type": "{{{type}}}", "validation": {{{validation}}}, "metadata": { "page": "A" } }
              ]
            }
            """;
        var app = TestApp
            .Empty()
            .WithFile("App/ui/Task_1/Settings.json", TaskSettingsJson(inherited))
            .WithFile("App/ui/Task_1/layouts/B.json", LayoutJson(component));

        var run = await UpgradeRun.Of(app, new NavigationValidation());

        var step = run.Step(Id);
        if (expectedEffect is null)
        {
            Assert.Equal(StepStatus.Completed, step.Status);
            Assert.Empty(step.Findings);
        }
        else
        {
            Assert.Equal(StepStatus.Manual, step.Status);
            var finding = Assert.Single(step.Findings);
            Assert.Equal("layouts.navigationOverride", finding.Code);
            Assert.Equal("validation", finding.Evidence[0].Symbol);
            Assert.Contains(
                "component 'custom', actions[1].validation (action '" + id + "')",
                finding.Message,
                StringComparison.Ordinal
            );
            Assert.Contains(expectedEffect, finding.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task NoUiIsSilent()
    {
        var run = await UpgradeRun.Of(TestApp.Empty(), new NavigationValidation());

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Empty(run.Findings);
    }

    [Fact]
    public async Task LegacyRootLayoutsAreSupported()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/ui/Settings.json", TaskSettingsJson(CurrentRequired))
            .WithFile("App/ui/layouts/B.json", LayoutJson(NavigationComponent(CurrentAll)));

        var run = await UpgradeRun.Of(app, new NavigationValidation());

        Assert.Contains(
            "App/ui/layouts/B.json",
            Assert.Single(run.Step(Id).Findings).Message,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("Required", true, false)]
    [InlineData("Required", true, true)]
    [InlineData("All", false, false)]
    [InlineData("All", false, true)]
    public async Task AfterTaskFoldersChecksMigratedGlobalSettingsAndReportsFinalPath(
        string inheritedCategory,
        bool requiresReview,
        bool customButton
    )
    {
        var component = customButton
            ? """
                { "id": "navigation", "type": "CustomButton", "actions": [
                  { "id": "nextPage", "type": "ClientAction", "validation": { "page": "current", "show": ["All"] } }
                ] }
                """
            : """
                { "id": "navigation", "type": "NavigationButtons", "validateOnNext": { "page": "current", "show": ["All"] } }
                """;
        var app = TestApp
            .Empty()
            .WithFile(
                "App/ui/layout-sets.json",
                $$$"""
                {
                  "sets": [{ "id": "form", "dataType": "Model", "tasks": ["Task_1"] }],
                  "uiSettings": { "validationOnNavigation": { "page": "current", "show": ["{{{inheritedCategory}}}"] } }
                }
                """
            )
            .WithFile("App/ui/form/Settings.json", """{"pages":{"order":["A","B","C"]}}""")
            .WithFile("App/ui/form/layouts/B.json", $$"""{ "data": { "layout": [ {{component}} ] } }""");

        // Run TaskFolders (plus its required checks) followed by NavigationValidation.
        var run = await UpgradeRun.Of(
            app,
            new LayoutComponents(),
            new RuleConfigurations(),
            new OrganizationLookups(),
            new BindingNames(),
            new DeprecatedLayoutProperties(),
            new ConditionalRendering(),
            new DataProcessing(),
            new TaskFolders(),
            new NavigationValidation()
        );

        Assert.Null(run.Result.Find(AppPath.Parse("App/ui/layout-sets.json")));
        var step = run.Step(Id);
        if (requiresReview)
        {
            Assert.Equal(StepStatus.Manual, step.Status);
            var finding = Assert.Single(step.Findings);
            Assert.Contains("App/ui/Task_1/layouts/B.json", finding.Message, StringComparison.Ordinal);
            Assert.Contains("App/ui/Settings.json", finding.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(StepStatus.Completed, step.Status);
            Assert.Empty(step.Findings);
        }
    }
}
