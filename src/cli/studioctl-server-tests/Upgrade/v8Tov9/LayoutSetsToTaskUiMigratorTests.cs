using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class LayoutSetsToTaskUiMigratorTests : IDisposable
{
    private const string PageWithSubform =
        """{ "data": { "layout": [{ "id": "sub", "type": "Subform", "layoutSet": "subform" }] } }""";

    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private LayoutSetPlan Migrate() => _app.MoveLayouts();

    [Fact]
    public void MigrationPreservesUnrelatedUncommittedWhitespaceInJsonStrings()
    {
        _app.Write("ui/layout-sets.json", """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""");
        _app.Write("ui/form/layouts/Page.json", "{}");
        _app.Write("ui/extra.json", """{"title":"AB"}""");
        _app.CommitEverything();
        _app.Write("ui/extra.json", """{"title":"A B"}""");
        var before = _app.ReadBytes("ui/extra.json");

        var result = Migrate();

        Assert.True(result.LayoutSetsDeleted);
        Assert.Equal(before, _app.ReadBytes("ui/extra.json"));
    }

    [Fact]
    public async Task MissingDataTypeRetainsTheMappingAndReturnsManualFollowUp()
    {
        using var app = CalculationExpressionMigrationTests.CreateApp();
        const string mapping = """{"sets":[{"id":"form","tasks":["Task_1"]}]}""";
        app.Write("ui/layout-sets.json", mapping);
        var report = new UpgradeReport();

        var result = await OfflineUpgrade.Run(app.Root, report);

        Assert.Equal(UpgradeOutcome.Manual, result);
        var action = Assert.Single(report.Findings, f => f.Code == "layouts.missingDataType");
        Assert.Equal(UpgradeFindingKind.Manual, action.Kind);
        Assert.Contains("Task_1", action.Message, StringComparison.Ordinal);
        Assert.Contains("form", action.Message, StringComparison.Ordinal);
        var evidence = Assert.Single(action.Evidence);
        Assert.Equal("App/ui/layout-sets.json", evidence.Path);
        Assert.Equal("form", evidence.Symbol);
        Assert.Equal(mapping, app.Read("ui/layout-sets.json"));
        Assert.Equal(app.Read("ui/form/layouts/page.json"), app.Read("ui/Task_1/layouts/page.json"));

        var repeat = app.MoveLayouts();
        Assert.Empty(repeat.Edits);
        Assert.Equal(action.Code, Assert.Single(repeat.Findings).Code);
    }

    [Theory]
    [InlineData("Task_1")]
    [InlineData("Task_1", "Task_2")]
    [InlineData("form", "Task_2")]
    public async Task UnresolvedRequirementsFollowEachTaskPageOnRepeat(params string[] tasks)
    {
        using var app = CalculationExpressionMigrationTests.CreateApp();
        var destinations = System.Text.Json.JsonSerializer.Serialize(tasks);
        app.Write("ui/layout-sets.json", $$"""{"sets":[{"id":"form","dataType":"model","tasks":{{destinations}}}]}""");
        app.Write(
            "ui/form/layouts/page.json",
            """{"data":{"layout":[{"id":"item","type":"RepeatingGroup","required":true,"minCount":0}]}}"""
        );
        app.Write("ui/form/resources/icon.svg", "<svg />");
        var first = new UpgradeReport();
        var repeat = new UpgradeReport();

        await OfflineUpgrade.Run(app.Root, first);
        await OfflineUpgrade.Run(app.Root, repeat);

        var expectedPages = tasks
            .Select(task => $"App/ui/{task}/layouts/page.json")
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Contains(first.Findings, f => f.Code == "layouts.movedFolders");
        Assert.DoesNotContain(repeat.Findings, f => f.Code == "layouts.movedFolders");
        foreach (var task in tasks)
            Assert.True(File.Exists(Path.Combine(app.Root, "App", "ui", task, "layouts", "page.json")));
        if (!tasks.Contains("form", StringComparer.Ordinal))
            Assert.False(File.Exists(Path.Combine(app.Root, "App", "ui", "form", "layouts", "page.json")));

        var original = Assert.Single(first.Findings, f => f.Code == "layouts.minimum");
        Assert.Equal("App/ui/form/layouts/page.json", Assert.Single(original.Evidence).Path);
        var repeated = repeat
            .Findings.Where(f => f.Code == "layouts.minimum")
            .OrderBy(f => Assert.Single(f.Evidence).Path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expectedPages, repeated.Select(f => Assert.Single(f.Evidence).Path));
        Assert.All(
            repeated,
            finding =>
            {
                Assert.Equal(UpgradeFindingKind.Manual, finding.Kind);
                Assert.Contains("RepeatingGroup 'item'", finding.Message, StringComparison.Ordinal);
                Assert.Contains("minCount", finding.Message, StringComparison.Ordinal);
            }
        );
    }

    [Theory]
    [InlineData("data")]
    [InlineData("payment")]
    [InlineData("signing")]
    public void BindingInsertsOnlyTheMissingPropertyAndPreservesCommentsAndEncoding(string taskType)
    {
        WriteBinding(taskType);
        const string before =
            "// { leading comment\r\n{\r\n  \"pages\" : { \"order\" : [\"A B\"] }, // comment\r\n}\r\n";
        _app.WriteBytes("ui/form/Settings.json", [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(before)]);
        var first = Migrate();
        var second = Migrate();

        Assert.True(first.LayoutSetsDeleted);
        Assert.Empty(first.Findings);
        Assert.False(second.LayoutSetsDeleted);
        const string expected =
            "// { leading comment\r\n{\r\n  \"defaultDataType\": \"model\",\r\n  \"pages\" : { \"order\" : [\"A B\"] }, // comment\r\n}\r\n";
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(expected)];
        Assert.Equal(bytes, _app.ReadBytes("ui/Task_1/Settings.json"));
    }

    [Theory]
    [InlineData("""{"defaultDataType":"other"}""")]
    [InlineData("""{"defaultDataType":"model","defaultDataType":"other"}""")]
    [InlineData("""{"defaultDataType":1}""")]
    [InlineData("""{"pages":""")]
    public void ConflictingOrInvalidDestinationPreservesEverySource(string settings)
    {
        WriteBinding("data");
        _app.Write("ui/Task_1/Settings.json", settings);
        const string mapping = """{"sets":[{"id":"form","dataType":"model","tasks":["First","Task_1"]}]}""";
        _app.Write("ui/layout-sets.json", mapping);

        var result = Migrate();

        var action = Assert.Single(result.Findings);
        Assert.Equal("layouts.settingsConflict", action.Code);
        Assert.Empty(result.Edits);
        Assert.Contains(action.Evidence, e => e.Path == "App/ui/Task_1/Settings.json");
        Assert.False(result.LayoutSetsDeleted);
        Assert.Equal(mapping, _app.Read("ui/layout-sets.json"));
        Assert.Equal(settings, _app.Read("ui/Task_1/Settings.json"));
        Assert.False(Directory.Exists(Path.Combine(_app.Root, "App", "ui", "First")));
    }

    [Fact]
    public void ASettingsChangeAfterPreflightStopsTheEdit()
    {
        WriteBinding("data");
        const string edit = """{"pages":{"order":["Second"]}}""";
        _app.Write("ui/form/Settings.json", "{}");
        var migrator = new LayoutSetsToTaskUiMigrator(_app.App);
        var proposal = migrator.Plan();
        _app.Write("ui/form/Settings.json", edit);

        Assert.Throws<IOException>(() => TempAppFolder.Apply(proposal));
        Assert.True(File.Exists(Path.Combine(_app.Root, "App", "ui", "layout-sets.json")));
        Assert.False(Directory.Exists(Path.Combine(_app.Root, "App", "ui", "Task_1")));
        Assert.Equal(edit, _app.Read("ui/form/Settings.json"));
    }

    [Fact]
    public void PreservesExistingBindingAndDoesNotReserializeTheSettings()
    {
        WriteBinding("payment");
        const string settings = """{ "defaultDataType":"model", "extra" : "A B" }""";
        _app.Write("ui/form/Settings.json", settings);

        var result = Migrate();

        Assert.True(result.LayoutSetsDeleted);
        Assert.Equal(settings, _app.Read("ui/Task_1/Settings.json"));
    }

    [Theory]
    [InlineData(null, "layouts.metadataUnavailable")]
    [InlineData("{", "layouts.metadataUnavailable")]
    [InlineData("""{"dataTypes":[{"id":"other"}]}""", "layouts.undeclaredDataType")]
    public void UnavailableOrUnresolvedDataTypeKeepsMapping(string? metadata, string code)
    {
        WriteBinding("signing");
        if (metadata is null)
            File.Delete(Path.Combine(_app.Root, "App", "config", "applicationmetadata.json"));
        else
            _app.Write("config/applicationmetadata.json", metadata);

        var result = Migrate();

        Assert.False(result.LayoutSetsDeleted);
        var action = Assert.Single(result.Findings);
        Assert.Equal(code, action.Code);
        Assert.Contains(action.Evidence, e => e.Path == "App/config/applicationmetadata.json");
    }

    [Theory]
    [InlineData("""{"id":"other","dataType":"missing"}""", "layouts.undeclaredDataType")]
    [InlineData("""{"id":"other","tasks":["Task_2"]}""", "layouts.unknownTaskType")]
    public void AnUnresolvedBindingDoesNotWithholdAnIndependentTaskFolder(string other, string issue)
    {
        WriteBinding("data");
        _app.Write(
            "config/process/process.bpmn",
            BpmnBuilder.Process(BpmnBuilder.Task("Task_1", "data"), BpmnBuilder.Task("Task_2", "custom"))
        );
        var mapping = $$"""{"sets":[{"id":"form","tasks":["Task_1"],"dataType":"model"},{{other}}]}""";
        _app.Write("ui/layout-sets.json", mapping);
        _app.Write("ui/other/layouts/Page.json", "{}");

        var initial = Migrate();

        Assert.False(initial.LayoutSetsDeleted);
        Assert.Equal(issue, Assert.Single(initial.Findings).Code);
        Assert.Equal(mapping, _app.Read("ui/layout-sets.json"));
        Assert.Equal("{}", _app.Read("ui/form/layouts/Page.json"));
        Assert.Equal("{}", _app.Read("ui/Task_1/layouts/Page.json"));
        Assert.Equal("{}", _app.Read("ui/other/layouts/Page.json"));
        Assert.False(File.Exists(Path.Join(_app.Root, "App/ui/other/Settings.json")));
        Assert.False(Directory.Exists(Path.Join(_app.Root, "App/ui/Task_2")));
        Assert.Empty(initial.VerifiedTaskFolders);

        var repeat = Migrate();
        Assert.Empty(repeat.Edits);
        Assert.Equal("Task_1", Assert.Single(repeat.VerifiedTaskFolders));
        Assert.Equal(issue, Assert.Single(repeat.Findings).Code);

        _app.Write(
            "ui/layout-sets.json",
            """{"sets":[{"id":"form","tasks":["Task_1"],"dataType":"model"},{"id":"other","dataType":"model"}]}"""
        );
        var resumed = Migrate();
        Assert.True(resumed.LayoutSetsDeleted);
        Assert.Empty(resumed.Findings);
        Assert.Equal("{}", _app.Read("ui/Task_1/layouts/Page.json"));
        Assert.Empty(Migrate().Edits);
    }

    [Theory]
    [InlineData("model", true)]
    [InlineData("extra", true)]
    [InlineData("missing", false)]
    public void CarryingAnExistingReferenceDoesNotRequireChoosingBetweenDeclarations(string id, bool canCopy)
    {
        WriteBinding("data");
        const string metadata = """{"dataTypes":[{"id":"extra"},{"id":"model"},{"ID":"extra"}]}""";
        var mapping = $$$"""{"sets":[{"id":"form","dataType":"{{{id}}}","tasks":["Task_1","Task_2"]}]}""";
        _app.Write("config/applicationmetadata.json", metadata);
        _app.Write("ui/layout-sets.json", mapping);

        var result = Migrate();

        Assert.Equal(canCopy, result.LayoutSetsDeleted);
        Assert.Equal(metadata, _app.Read("config/applicationmetadata.json"));
        if (!canCopy)
        {
            Assert.Equal(mapping, _app.Read("ui/layout-sets.json"));
            Assert.All(result.Findings, f => Assert.Equal("layouts.undeclaredDataType", f.Code));
            Assert.Empty(result.Edits);
            return;
        }

        Assert.Empty(result.Findings);
        foreach (var task in new[] { "Task_1", "Task_2" })
        {
            Assert.Equal("{}", _app.Read($"ui/{task}/layouts/Page.json"));
            var settings = System.Text.Json.Nodes.JsonNode.Parse(_app.Read($"ui/{task}/Settings.json"));
            Assert.Equal(id, settings?["defaultDataType"]?.GetValue<string>());
        }
    }

    [Theory]
    [InlineData("FEEDBACK")]
    [InlineData(" pdf ")]
    [InlineData("custom")]
    public async Task AnUnknownTaskTypeCannotAuthorizeRemovalOfAnUnboundMapping(string type)
    {
        const string mapping = """{"sets":[{"id":"form","tasks":["Task_1"]}]}""";
        _app.WriteRepository(
            TaskBindingApps
                .SingleTask(type)
                .WithFile("App/ui/layout-sets.json", mapping)
                .WithFile("App/ui/form/layouts/Page.json", """{"data":{"layout":[]}}""")
        );
        var report = new UpgradeReport();

        var result = await OfflineUpgrade.Run(_app.Root, report);

        Assert.Equal(UpgradeOutcome.Manual, result);
        var action = Assert.Single(report.Findings, f => f.RuleId == "layouts.tasks");
        Assert.Equal("layouts.unknownTaskType", action.Code);
        Assert.Equal(UpgradeFindingKind.Manual, action.Kind);
        Assert.Contains("Task_1", action.Message, StringComparison.Ordinal);
        Assert.Equal(
            ["App/config/process/process.bpmn", "App/ui/layout-sets.json"],
            action.Evidence.Select(e => e.Path)
        );
        Assert.Equal(["Task_1", "form"], action.Evidence.Select(e => e.Symbol));
        Assert.Equal(mapping, _app.Read("ui/layout-sets.json"));
        Assert.False(Directory.Exists(Path.Join(_app.Root, "App/ui/Task_1")));
    }

    [Theory]
    [InlineData("feedback")]
    [InlineData("pdf")]
    [InlineData("subformPdf")]
    public void OptionalBindingDoesNotBlockMigration(string taskType)
    {
        WriteBinding(taskType);
        _app.Write("ui/layout-sets.json", """{"sets":[{"id":"form","tasks":["Task_1"]}]}""");

        var result = Migrate();

        Assert.True(result.LayoutSetsDeleted);
        Assert.Empty(result.Findings);
    }

    private void WriteBinding(string taskType)
    {
        _app.Write("ui/layout-sets.json", """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""");
        _app.Write("ui/form/layouts/Page.json", "{}");
        _app.Write("config/process/process.bpmn", BpmnBuilder.Process(BpmnBuilder.Task("Task_1", taskType)));
        _app.Write("config/applicationmetadata.json", """{"dataTypes":[{"id":"model"}]}""");
    }

    [Fact]
    public void FileAtDestinationPreventsEveryCopy()
    {
        const string mapping = """
            { "sets": [
              { "id": "first", "dataType": "Main", "tasks": ["Task_1"] },
              { "id": "second", "dataType": "Main", "tasks": ["Task_2"] }
            ] }
            """;
        _app.Write("ui/layout-sets.json", mapping);
        _app.Write("ui/first/layouts/Page.json", "{}");
        _app.Write("ui/second/layouts/Page.json", "{}");
        _app.Write("ui/Task_2", "Keep this file");

        var result = Migrate();

        var finding = Assert.Single(result.Findings);
        Assert.Equal("layouts.destinationCollision", finding.Code);
        Assert.Contains("Task_2", finding.Message, StringComparison.Ordinal);
        Assert.False(result.LayoutSetsDeleted);
        Assert.Equal(mapping, _app.Read("ui/layout-sets.json"));
        Assert.Equal("Keep this file", _app.Read("ui/Task_2"));
        Assert.False(Directory.Exists(Path.Combine(_app.Root, "App", "ui", "Task_1")));
    }

    [Fact]
    public void ConflictingTaskMappingsAreReportedWithoutPartiallyMovingAnything()
    {
        const string layoutSets = """
            {
              "sets": [
                { "id": "main", "dataType": "Main", "tasks": ["Task_1"] },
                { "id": "subform", "dataType": "Subform", "tasks": ["Task_1"] }
              ]
            }
            """;
        _app.Write("ui/layout-sets.json", layoutSets);
        _app.Write("ui/main/layouts/Page.json", "{}");
        _app.Write("ui/subform/layouts/Page.json", "{}");

        var first = Migrate();
        var second = Migrate();

        Assert.False(first.LayoutSetsDeleted);
        var action = Assert.Single(first.Findings);
        Assert.Equal("layouts.duplicateDestination", action.Code);
        Assert.Equal(UpgradeFindingKind.Manual, action.Kind);
        Assert.Contains("Task_1", action.Message, StringComparison.Ordinal);
        Assert.Equal(
            [
                new UpgradeEvidence("App/ui/layout-sets.json", 0, "main"),
                new UpgradeEvidence("App/ui/layout-sets.json", 0, "subform"),
            ],
            action.Evidence
        );
        Assert.Equal(action.Evidence, Assert.Single(second.Findings).Evidence);
        Assert.Equal(layoutSets, _app.Read("ui/layout-sets.json"));
        Assert.True(Directory.Exists(Path.Combine(_app.Root, "App", "ui", "main")));
        Assert.True(Directory.Exists(Path.Combine(_app.Root, "App", "ui", "subform")));
        Assert.False(Directory.Exists(Path.Combine(_app.Root, "App", "ui", "Task_1")));
    }

    [Theory]
    [InlineData(PageWithSubform)]
    [InlineData(
        """
            {
              // Entries are filled in on the subform's own pages.
              "data": { "layout": [{ "id": "sub", "type": "Subform", "layoutSet": "subform", },], },
            }
            """
    )]
    public void SubformReferencedSetKeepsItsFolderEvenWithTasks(string mainPage)
    {
        WriteMainAndSubformSetsForTask1(mainPage);

        var result = Migrate();

        Assert.Empty(result.Findings);
        Assert.True(result.LayoutSetsDeleted);
        Assert.True(File.Exists(Path.Combine(_app.Root, "App", "ui", "Task_1", "layouts", "Page.json")));
        Assert.True(File.Exists(Path.Combine(_app.Root, "App", "ui", "subform", "layouts", "Page.json")));
        Assert.False(Directory.Exists(Path.Combine(_app.Root, "App", "ui", "main")));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{ "data": [] }""")]
    [InlineData("""{ "data": { "layout": {} } }""")]
    [InlineData("""{ "data": """)]
    public void JsonThatIsNotALayoutDoesNotStopTheSubformScan(string notALayout)
    {
        WriteMainAndSubformSetsForTask1(PageWithSubform);
        _app.Write("ui/main/layouts/Notes.json", notALayout);

        var result = Migrate();

        Assert.Empty(result.Findings);
        Assert.True(result.LayoutSetsDeleted);
        Assert.True(File.Exists(Path.Combine(_app.Root, "App", "ui", "subform", "layouts", "Page.json")));
    }

    [Fact]
    public void SetMarkedAsSubformKeepsItsFolderEvenWithTasks()
    {
        // Studio marks a subform's set with "type": "subform", also before any Subform component uses it.
        _app.Write(
            "ui/layout-sets.json",
            """
            {
              "sets": [
                { "id": "main", "dataType": "Main", "tasks": ["Task_1"] },
                { "id": "subform", "dataType": "Subform", "type": "subform", "tasks": ["Task_1"] }
              ]
            }
            """
        );
        _app.Write("ui/main/layouts/Page.json", "{ \"data\": { \"layout\": [] } }");
        _app.Write("ui/subform/layouts/Page.json", "{ \"data\": { \"layout\": [] } }");

        var result = Migrate();

        Assert.Empty(result.Findings);
        Assert.True(result.LayoutSetsDeleted);
        Assert.True(File.Exists(Path.Combine(_app.Root, "App", "ui", "Task_1", "layouts", "Page.json")));
        Assert.True(File.Exists(Path.Combine(_app.Root, "App", "ui", "subform", "layouts", "Page.json")));
        Assert.Contains("\"type\": \"subform\"", _app.Read("ui/subform/Settings.json"), StringComparison.Ordinal);
        Assert.DoesNotContain("\"type\"", _app.Read("ui/Task_1/Settings.json"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "id": "subform", "dataType": "Subform", "type": "subform", "tasks": ["Task_2"] }""", true)]
    [InlineData("""{ "id": "subform", "dataType": "Subform", "tasks": ["Task_2"] }""", false)]
    public void TaskOnlyASubformSetListsNeedsManualReview(string subformSet, bool marked)
    {
        // The v8 app showed the subform's pages for Task_2, which the subform's folder is not moved to.
        _app.Write(
            "ui/layout-sets.json",
            $$"""{ "sets": [{ "id": "main", "dataType": "Main", "tasks": ["Task_1"] }, {{subformSet}}] }"""
        );
        _app.Write("ui/main/layouts/Page.json", PageWithSubform);
        _app.Write("ui/subform/layouts/Page.json", "{ \"data\": { \"layout\": [] } }");

        var original = _app.ReadBytes("ui/layout-sets.json");
        var result = Migrate();
        var repeated = Migrate();

        Assert.False(result.LayoutSetsDeleted);
        Assert.False(repeated.LayoutSetsDeleted);
        Assert.Equal(original, _app.ReadBytes("ui/layout-sets.json"));
        Assert.True(File.Exists(Path.Combine(_app.Root, "App", "ui", "main", "layouts", "Page.json")));
        Assert.False(Directory.Exists(Path.Combine(_app.Root, "App", "ui", "Task_1")));
        Assert.Equivalent(result.Findings, repeated.Findings);
        Assert.True(File.Exists(Path.Combine(_app.Root, "App", "ui", "subform", "layouts", "Page.json")));
        Assert.False(Directory.Exists(Path.Combine(_app.Root, "App", "ui", "Task_2")));
        var action = Assert.Single(result.Findings);
        Assert.Equal("layouts.subformTask", action.Code);
        Assert.Equal(UpgradeFindingKind.Manual, action.Kind);
        Assert.Contains("Task_2", action.Message, StringComparison.Ordinal);
        Assert.Equal(marked, action.Message.Contains("remove \"type\"", StringComparison.Ordinal));
        Assert.Equal(new UpgradeEvidence("App/ui/layout-sets.json", 0, "subform"), Assert.Single(action.Evidence));
    }

    [Fact]
    public void CompatiblePartialCopyIsCompletedAndCanThenBeRunAgain()
    {
        _app.Write(
            "ui/layout-sets.json",
            """
            {
              "sets": [
                { "id": "legacy", "dataType": "Main", "tasks": ["Task_1"] }
              ]
            }
            """
        );
        _app.Write("ui/legacy/layouts/Page.json", "{ \"data\": { \"layout\": [] } }");
        _app.Write("ui/Task_1/layouts/Page.json", "{ \"data\": { \"layout\": [] } }");

        var resumed = Migrate();
        var repeated = Migrate();

        Assert.True(resumed.LayoutSetsDeleted);
        Assert.False(repeated.LayoutSetsDeleted);
        Assert.DoesNotContain(resumed.Edits, edit => edit.Path == "Task_1/layouts/Page.json");
        Assert.Contains(
            resumed.Edits,
            edit => edit is WorkspaceEdit.DeleteFile && edit.Path == "legacy/layouts/Page.json"
        );
        Assert.Empty(repeated.Edits);
        Assert.False(File.Exists(Path.Combine(_app.Root, "App", "ui", "layout-sets.json")));
        Assert.False(Directory.Exists(Path.Combine(_app.Root, "App", "ui", "legacy")));
        Assert.True(File.Exists(Path.Combine(_app.Root, "App", "ui", "Task_1", "layouts", "Page.json")));
        Assert.Contains(
            "\"defaultDataType\": \"Main\"",
            _app.Read("ui/Task_1/Settings.json"),
            StringComparison.Ordinal
        );
    }

    /// <summary>A main set and the set its Subform component uses, both listing task Task_1.</summary>
    private void WriteMainAndSubformSetsForTask1(string mainPage)
    {
        _app.Write(
            "ui/layout-sets.json",
            """
            {
              "sets": [
                { "id": "main", "dataType": "Main", "tasks": ["Task_1"] },
                { "id": "subform", "dataType": "Subform", "tasks": ["Task_1"] }
              ]
            }
            """
        );
        _app.Write("ui/main/layouts/Page.json", mainPage);
        _app.Write("ui/subform/layouts/Page.json", "{ \"data\": { \"layout\": [] } }");
    }
}
