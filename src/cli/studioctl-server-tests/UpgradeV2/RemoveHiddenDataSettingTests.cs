using System.Text;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class RemoveHiddenDataSettingTests
{
    private const string Id = "app.removeHiddenDataSetting";
    private const string SettingsPath = "App/appsettings.json";
    private const string LayoutPath = "App/ui/form/layouts/Page1.json";

    private const string AppSettings = """
        {
          "AppSettings": {
            "AppOidcProvider": "altinn"
          },
          "Logging": { "LogLevel": { "Default": "Information" } }
        }

        """;

    private const string HiddenBoundComponent = """
        { "id": "name", "type": "Input", "dataModelBindings": { "simpleBinding": "Model.Name" }, "hidden": true }
        """;

    private static TestApp AppWithLayout(
        string components,
        string pageProperties = "",
        string layoutPath = LayoutPath,
        string appSettings = AppSettings
    ) =>
        TestApp
            .Empty()
            .WithFile(SettingsPath, appSettings)
            .WithFile(layoutPath, $$"""{ "data": { {{pageProperties}} "layout": [ {{components}} ] } }""");

    [Fact]
    public async Task HiddenExpressionOnBoundComponentSetsTheSettingInTheExistingSection()
    {
        var app = AppWithLayout(
            """
            { "id": "name", "type": "Input", "dataModelBindings": { "simpleBinding": "Model.Name" },
              "hidden": ["equals", ["dataModel", "Model.Show"], false] },
            { "id": "visible", "type": "Input", "dataModelBindings": { "simpleBinding": "Model.Other" } }
            """
        );

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(FindingKind.Changed, finding.Kind);
        Assert.Equal("hiddenData.keep", finding.Code);
        Assert.Contains("such as App/ui/form/layouts/Page1.json: name (1 in total)", finding.Message);
        Assert.DoesNotContain("visible", finding.Message, StringComparison.Ordinal);
        Assert.Contains("set AppSettings:RemoveHiddenData to false", finding.Message, StringComparison.Ordinal);
        Assert.Contains("\"removeWhenHidden\": false", finding.Message, StringComparison.Ordinal);
        Assert.Equal(
            """
            {
              "AppSettings": {
                "AppOidcProvider": "altinn",
                "RemoveHiddenData": false
              },
              "Logging": { "LogLevel": { "Default": "Information" } }
            }

            """,
            run.Text(SettingsPath)
        );
    }

    [Fact]
    public async Task MissingSectionIsCreated()
    {
        var app = AppWithLayout(
            HiddenBoundComponent,
            appSettings: "{\n    \"Logging\": { \"LogLevel\": { \"Default\": \"Information\" } }\n}\n"
        );

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Contains("\"AppSettings\"", run.Text(SettingsPath), StringComparison.Ordinal);
        Assert.Contains("\"RemoveHiddenData\": false", run.Text(SettingsPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmptySectionGetsTheSettingWithoutAComma()
    {
        var app = AppWithLayout(HiddenBoundComponent, appSettings: "{\n  \"AppSettings\": {\n  }\n}\n");

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.True(AppSettingsDocument.TryParse(Encoding.UTF8.GetBytes(run.Text(SettingsPath)), out var doc, out _));
        Assert.True(new AppSettingsParser(doc).TryParse(V9Settings.RemoveHiddenData, out var value, out _));
        Assert.False(value?.Value);
    }

    [Fact]
    public async Task BomLineEndingsCommentsAndTrailingCommasArePreserved()
    {
        const string original =
            "{\r\n\t// Local overrides\r\n\t\"appSettings\": { // case-insensitive\r\n"
            + "\t\t\"AppOidcProvider\": \"altinn\",\r\n\t},\r\n}\r\n";
        byte[] bytes = [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(original)];
        var snapshot = AppSnapshot.Create([
            KeyValuePair.Create(AppPath.Parse(SettingsPath), new AppFileContent(() => bytes)),
            KeyValuePair.Create(
                AppPath.Parse(LayoutPath),
                new AppFileContent(() =>
                    Encoding.UTF8.GetBytes($$"""{ "data": { "layout": [ {{HiddenBoundComponent}} ] } }""")
                )
            ),
        ]);

        var run = await UpgradeRun.Of(snapshot, new RemoveHiddenDataSetting());

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        var resultBytes = run.Result.Find(AppPath.Parse(SettingsPath))?.Content.Bytes.ToArray();
        Assert.NotNull(resultBytes);
        Assert.True(resultBytes.AsSpan().StartsWith(Encoding.UTF8.Preamble));
        var text = run.Text(SettingsPath);
        Assert.Contains("// Local overrides", text, StringComparison.Ordinal);
        Assert.Contains("// case-insensitive", text, StringComparison.Ordinal);
        Assert.Contains("\"RemoveHiddenData\": false", text, StringComparison.Ordinal);
        Assert.Contains("\r\n", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("App/appsettings.json", "true")]
    [InlineData("App/appsettings.json", "false")]
    [InlineData("App/appsettings.Production.json", "true")]
    public async Task SettingAlreadySetIsSilentAndUntouched(string file, string value)
    {
        var configured = $$"""{ "appSettings": { "removeHiddenData": {{value}} } }""";
        var app = AppWithLayout(HiddenBoundComponent).WithFile(file, configured);

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Empty(run.Findings);
        Assert.Equal(configured, run.Text(file));
        if (file != SettingsPath)
            Assert.Equal(AppSettings, run.Text(SettingsPath));
    }

    [Fact]
    public async Task FlattenedSettingIsSilentAndUntouched()
    {
        const string appSettings = """
            {
              "appSettings:removeHiddenData": true,
              "AppSettings": { "AppOidcProvider": "altinn" }
            }
            """;
        var app = AppWithLayout(HiddenBoundComponent, appSettings: appSettings);

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        Assert.Empty(run.Findings);
        Assert.Equal(appSettings, run.Text(SettingsPath));
    }

    [Fact]
    public async Task SingleLineAppSettingsIsEditedSafely()
    {
        var app = AppWithLayout(
            HiddenBoundComponent,
            appSettings: """{ "AppSettings": { "AppOidcProvider": "altinn" } }"""
        );

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Contains("\"RemoveHiddenData\": false", run.Text(SettingsPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NonObjectAppSettingsSectionGetsAManualFindingAndIsUnchanged()
    {
        const string badSection = """{ "AppSettings": "not an object" }""";
        var app = AppWithLayout(HiddenBoundComponent, appSettings: badSection);

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal("hiddenData.review", finding.Code);
        Assert.Contains("\"AppSettings\": { \"RemoveHiddenData\": false }", finding.Message, StringComparison.Ordinal);
        Assert.Contains("Page1.json: name (1 in total)", finding.Message, StringComparison.Ordinal);
        Assert.Equal(badSection, run.Text(SettingsPath));
    }

    [Fact]
    public async Task InvalidJsonAppSettingsBlocksTheMigrationAndIsUnchanged()
    {
        var app = AppWithLayout(HiddenBoundComponent, appSettings: "not json");

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
        Assert.Equal("file.unreadable", Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal("not json", run.Text(SettingsPath));
    }

    [Fact]
    public async Task MissingAppSettingsFileGetsAManualFinding()
    {
        var app = TestApp.Empty().WithFile(LayoutPath, $$"""{ "data": { "layout": [ {{HiddenBoundComponent}} ] } }""");

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal("hiddenData.review", Assert.Single(step.Findings).Code);
        Assert.Null(run.Result.Find(AppPath.Parse(SettingsPath)));
    }

    [Fact]
    public async Task HiddenPageWithBoundComponentSetsTheSetting()
    {
        var app = AppWithLayout(
            """{ "id": "name", "type": "Input", "dataModelBindings": { "simpleBinding": "Model.Name" } }""",
            pageProperties: """ "hidden": ["equals", ["dataModel", "Model.Show"], false], """
        );

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        Assert.Contains(
            "Page1.json (hidden page)",
            Assert.Single(run.Step(Id).Findings).Message,
            StringComparison.Ordinal
        );
        Assert.Contains("\"RemoveHiddenData\": false", run.Text(SettingsPath), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("FileUpload")]
    [InlineData("ImageUpload")]
    public async Task HiddenUploadWithoutBindingSetsTheSetting(string type)
    {
        var app = AppWithLayout($$"""{ "id": "attachments", "type": "{{type}}", "hidden": true }""");

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        Assert.Contains(
            "Page1.json: attachments",
            Assert.Single(run.Step(Id).Findings).Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task HiddenPageWithoutBoundComponentsIsSilent()
    {
        var app = AppWithLayout("""{ "id": "info", "type": "Paragraph" }""", pageProperties: """ "hidden": true, """);

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        Assert.Empty(run.Findings);
        Assert.Equal(AppSettings, run.Text(SettingsPath));
    }

    [Fact]
    public async Task HiddenRowSetsTheSetting()
    {
        var app = AppWithLayout(
            """
            { "id": "people", "type": "RepeatingGroup", "children": ["person"],
              "dataModelBindings": { "group": "Model.People" },
              "hiddenRow": ["equals", ["dataModel", "Model.People.Active"], false] },
            { "id": "person", "type": "Input", "dataModelBindings": { "simpleBinding": "Model.People.Name" } }
            """
        );

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        Assert.Contains(
            "Page1.json: people (hidden rows)",
            Assert.Single(run.Step(Id).Findings).Message,
            StringComparison.Ordinal
        );
        Assert.Contains("\"RemoveHiddenData\": false", run.Text(SettingsPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OptionsWithCheckedBindingSetsTheSetting()
    {
        var app = AppWithLayout(
            """
            { "id": "pets", "type": "Checkboxes", "optionsId": "pets", "deletionStrategy": "soft",
              "dataModelBindings": { "group": "Model.Pets", "simpleBinding": "Model.Pets.Type",
                "checked": "Model.Pets.IsChecked" } }
            """
        );

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        Assert.Contains(
            "Page1.json: pets (unchecked rows)",
            Assert.Single(run.Step(Id).Findings).Message,
            StringComparison.Ordinal
        );
        Assert.Contains("\"RemoveHiddenData\": false", run.Text(SettingsPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OptionsWithCheckedBindingThatKeepTheirDataAreSilent()
    {
        var app = AppWithLayout(
            """
            { "id": "pets", "type": "Checkboxes", "optionsId": "pets", "deletionStrategy": "soft",
              "dataModelBindings": { "group": "Model.Pets", "simpleBinding": "Model.Pets.Type",
                "checked": "Model.Pets.IsChecked" },
              "removeWhenHidden": false }
            """
        );

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        Assert.Empty(run.Findings);
        Assert.Equal(AppSettings, run.Text(SettingsPath));
    }

    [Fact]
    public async Task HiddenContainerWithBoundChildSetsTheSetting()
    {
        var app = AppWithLayout(
            """
            { "id": "section", "type": "Group", "children": ["name"], "hidden": true },
            { "id": "name", "type": "Input", "dataModelBindings": { "simpleBinding": "Model.Name" } }
            """
        );

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        Assert.Contains("Page1.json: section", Assert.Single(run.Step(Id).Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RemoveWhenHiddenFalseOnTheOnlyHiddenComponentIsSilent()
    {
        var app = AppWithLayout(
            """
            { "id": "name", "type": "Input", "dataModelBindings": { "simpleBinding": "Model.Name" },
              "hidden": true, "removeWhenHidden": false }
            """
        );

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        Assert.Empty(run.Findings);
        Assert.Equal(AppSettings, run.Text(SettingsPath));
    }

    [Fact]
    public async Task HiddenContainerWhoseBoundChildKeepsItsDataIsSilent()
    {
        var app = AppWithLayout(
            """
            { "id": "section", "type": "Group", "children": ["name"], "hidden": true },
            { "id": "name", "type": "Input", "dataModelBindings": { "simpleBinding": "Model.Name" },
              "removeWhenHidden": false }
            """
        );

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        Assert.Empty(run.Findings);
        Assert.Equal(AppSettings, run.Text(SettingsPath));
    }

    [Fact]
    public async Task NoHideableDataIsSilentAndUnchanged()
    {
        var app = AppWithLayout(
            """
            { "id": "name", "type": "Input", "dataModelBindings": { "simpleBinding": "Model.Name" }, "hidden": false },
            { "id": "info", "type": "Paragraph", "hidden": true },
            { "id": "people", "type": "RepeatingGroup", "dataModelBindings": { "group": "Model.People" },
              "hiddenRow": false },
            { "id": "pets", "type": "Checkboxes", "optionsId": "pets",
              "dataModelBindings": { "group": "Model.Pets", "simpleBinding": "Model.Pets.Type" } }
            """
        );

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        Assert.Empty(run.Findings);
        Assert.Equal(AppSettings, run.Text(SettingsPath));
    }

    [Fact]
    public async Task ManyAffectedComponentsListsFiveAndTheTotal()
    {
        var components = Enumerable
            .Range(1, 7)
            .Select(i =>
                $$"""{ "id": "field{{i}}", "type": "Input", "dataModelBindings": { "simpleBinding": "Model.F{{i}}" }, "hidden": true }"""
            );
        var app = AppWithLayout(string.Join(",", components));

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("hiddenData.keep", finding.Code);
        Assert.Equal(8, finding.Evidence.Count);
        Assert.Equal("AppSettings:RemoveHiddenData", finding.Evidence[0].Symbol);
        Assert.Equal("field7", finding.Evidence[^1].Symbol);
        Assert.Contains("Page1.json: field5 (7 in total)", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("field6", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadsV9UiFolders()
    {
        var app = AppWithLayout(HiddenBoundComponent, layoutPath: "App/ui/Task_1/layouts/Page1.json");

        var run = await UpgradeRun.Of(app, new RemoveHiddenDataSetting());

        Assert.Contains(
            "App/ui/Task_1/layouts/Page1.json: name",
            Assert.Single(run.Step(Id).Findings).Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task AfterConditionalRenderingAndTaskFoldersKeepsV8BehaviorForConvertedRule()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/ui/form/layouts/Page1.json",
                """
                { "data": { "layout": [
                  { "id": "target", "type": "Input", "dataModelBindings": { "simpleBinding": "Model.Target" } }
                ] } }
                """
            )
            .WithFile(
                "App/ui/form/RuleConfiguration.json",
                """
                {
                  "data": {
                    "conditionalRendering": {
                      "legacy-rule": {
                        "selectedFunction": "hideWhenYes",
                        "inputParams": { "value": "Model.Value" },
                        "selectedAction": "Hide",
                        "selectedFields": { "target": "target" }
                      }
                    }
                  }
                }
                """
            )
            .WithFile(
                "App/ui/form/RuleHandler.js",
                """
                var conditionalRuleHandlerObject = {
                  hideWhenYes: function (obj) { return obj.value === "yes"; }
                };
                """
            )
            .WithFile(
                "App/ui/layout-sets.json",
                """{ "sets": [ { "id": "form", "dataType": "Main", "tasks": ["Task_1"] } ] }"""
            )
            .WithFile(SettingsPath, AppSettings);

        var run = await UpgradeRun.Of(
            app,
            new LayoutComponents(),
            new RuleConfigurations(),
            new OrganizationLookups(),
            new BindingNames(),
            new DeprecatedLayoutProperties(),
            new ConditionalRendering(),
            new DataProcessing(),
            new RuleFiles(),
            new TaskFolders(),
            new RemoveHiddenDataSetting()
        );

        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Contains("App/ui/Task_1/layouts/Page1.json: target", finding.Message, StringComparison.Ordinal);
        Assert.Contains("\"RemoveHiddenData\": false", run.Text(SettingsPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AfterConditionalRenderingAndTaskFoldersIsQuietWithoutHiddenData()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/ui/form/layouts/Page1.json",
                """
                { "data": { "layout": [
                  { "id": "target", "type": "Input", "dataModelBindings": { "simpleBinding": "Model.Target" } }
                ] } }
                """
            )
            .WithFile(SettingsPath, AppSettings);

        var run = await UpgradeRun.Of(
            app,
            new LayoutComponents(),
            new RuleConfigurations(),
            new OrganizationLookups(),
            new BindingNames(),
            new DeprecatedLayoutProperties(),
            new ConditionalRendering(),
            new DataProcessing(),
            new RuleFiles(),
            new TaskFolders(),
            new RemoveHiddenDataSetting()
        );

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Empty(run.Step(Id).Findings);
        Assert.Equal(AppSettings, run.Text(SettingsPath));
    }
}
