using System.Text;
using System.Text.Json;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class LayoutSetMigrationTests
{
    private static readonly V9UiBindings _bindings = V9UiBindings.From(null, null, null, null);

    private static LayoutSetPlan Plan(Dictionary<string, byte[]> files)
    {
        var ui = new Dictionary<string, byte[]>(files, StringComparer.Ordinal);
        var mapping = ui.Remove(AppPaths.LayoutSetsFileName, out var bytes) ? bytes : null;
        return LayoutSetMigration.Plan(ui, _bindings, mapping);
    }

    private static Dictionary<string, byte[]> Documents() =>
        new(StringComparer.Ordinal)
        {
            ["layout-sets.json"] =
                """{"sets":[{"id":"form","dataType":"model","tasks":["A","B"]}],"uiSettings":{"compact":true}}"""u8.ToArray(),
            ["form/layouts/Page.json"] = """{"data":{"layout":[]}}"""u8.ToArray(),
            ["form/Settings.json"] = "// custom\r\n{\r\n  \"unknown\" : \"A B\",\r\n}\r\n"u8.ToArray(),
            ["form/assets/file.bin"] = [0, 255, 10],
        };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvertedSettingsMatchTheEstablishedTaskFolderFormat(bool withBom)
    {
        var files = Documents();
        files["form/Settings.json"] = """{"pages":{"order":["A","B"]},"custom":true}"""u8.ToArray();
        if (withBom)
            files["form/Settings.json"] = [.. Encoding.UTF8.Preamble, .. files["form/Settings.json"]];
        var plan = Plan(files);

        const string expected = """
            {
              "pages": {
                "order": [
                  "A",
                  "B"
                ]
              },
              "custom": true,
              "defaultDataType": "model"
            }
            """;
        var bytes = Assert
            .IsType<WorkspaceEdit.WriteFile>(Assert.Single(plan.Edits, edit => edit.Path.Value == "A/Settings.json"))
            .Proposed;
        Assert.Equal(Encoding.UTF8.GetBytes(expected.ReplaceLineEndings()), bytes);

        // A partial copy from a previous run can be completed using exactly the same representation.
        files["A/Settings.json"] = bytes;
        var resumed = Plan(files);
        Assert.Empty(resumed.Findings);
        Assert.DoesNotContain(resumed.Edits, edit => edit.Path.Value == "A/Settings.json");
        Assert.True(resumed.LayoutSetsDeleted);
    }

    [Fact]
    public void SettingsWithCommentsRetainTheirPreambleAndOriginalText()
    {
        var files = Documents();
        files["form/Settings.json"] = [.. Encoding.UTF8.Preamble, .. files["form/Settings.json"]];
        var plan = Plan(files);
        var settings = Assert
            .IsType<WorkspaceEdit.WriteFile>(Assert.Single(plan.Edits, edit => edit.Path.Value == "A/Settings.json"))
            .Proposed;
        Assert.True(settings.AsSpan().StartsWith("\uFEFF// custom\r\n"u8));
        Assert.Contains("\"unknown\" : \"A B\",\r\n", Encoding.UTF8.GetString(settings), StringComparison.Ordinal);
    }

    [Fact]
    public void OneBatchBindsAllCopiesPreservesUnrelatedBytesAndHasNoWorkOnReplay()
    {
        var files = Documents();
        var plan = Plan(files);

        Assert.Empty(plan.Findings);
        Assert.Equal(2, plan.CopiedFolderCount);
        Assert.Equal(1, plan.DeletedSourceFolderCount);
        Assert.Equal("form", Assert.Single(plan.Edits.OfType<WorkspaceEdit.DeleteEmptyDirectory>()).Path.Value);
        foreach (var (path, original) in Documents())
            Assert.Equal(original, files[path]);
        Assert.Distinct(plan.Edits.Select(edit => edit.Path));
        var result = new Dictionary<string, byte[]>(files, StringComparer.Ordinal);
        foreach (var edit in plan.Edits)
        {
            switch (edit)
            {
                case WorkspaceEdit.WriteFile write:
                    Assert.Equal(files.GetValueOrDefault(write.Path.Value), write.Expected);
                    result[write.Path.Value] = write.Proposed;
                    break;
                case WorkspaceEdit.DeleteFile delete:
                    Assert.Equal(files.GetValueOrDefault(delete.Path.Value), delete.Expected);
                    Assert.True(result.Remove(delete.Path.Value));
                    break;
                case WorkspaceEdit.DeleteEmptyDirectory:
                    break;
                default:
                    Assert.Fail($"Unexpected edit type: {edit.GetType().Name}");
                    break;
            }
        }

        Assert.DoesNotContain(result.Keys, path => files.ContainsKey(path));
        foreach (var task in new[] { "A", "B" })
        {
            Assert.Equal(files["form/assets/file.bin"], result[$"{task}/assets/file.bin"]);
            Assert.Equal(files["form/layouts/Page.json"], result[$"{task}/layouts/Page.json"]);
            var settings = result[$"{task}/Settings.json"];
            Assert.IsType<V9TaskSettingsEdit.Unchanged>(
                V9TaskSettingsEdit.EnsureDefaultDataType(_bindings, task, "model", settings)
            );
            Assert.Contains("\"unknown\" : \"A B\",\r\n", Encoding.UTF8.GetString(settings), StringComparison.Ordinal);
        }
        using var global = JsonDocument.Parse(result["Settings.json"]);
        Assert.True(global.RootElement.GetProperty("compact").GetBoolean());
        Assert.Empty(Plan(result).Edits);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"compact":false}""")]
    [InlineData("""{"compact":true,"preserve":1}""")]
    public void ConflictingGlobalUiSettingsBlockEveryEdit(string current)
    {
        var files = Documents();
        files["Settings.json"] = Encoding.UTF8.GetBytes(current);
        var plan = Plan(files);

        Assert.Empty(plan.Edits);
        Assert.Equal(0, plan.DeletedSourceFolderCount);
        var finding = Assert.Single(plan.Findings);
        Assert.Equal("layouts.globalSettingsConflict", finding.Code);
        Assert.Contains(finding.Evidence, e => e.Path.Value == "App/ui/layout-sets.json");
        Assert.Contains(finding.Evidence, e => e.Path.Value == "App/ui/Settings.json");
    }

    [Fact]
    public void EquivalentGlobalSettingsAreLeftByteForByte()
    {
        var files = Documents();
        files["Settings.json"] = "\uFEFF// keep\r\n{ \"compact\" : true, }\r\n"u8.ToArray();
        var plan = Plan(files);

        Assert.Empty(plan.Findings);
        Assert.True(plan.LayoutSetsDeleted);
        Assert.DoesNotContain(plan.Edits, edit => edit.Path.Value == "Settings.json");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("..")]
    [InlineData(".git")]
    [InlineData(".vs")]
    [InlineData("CON.txt")]
    [InlineData("com1")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("c:other")]
    [InlineData("layout-sets.json")]
    [InlineData("Settings.json")]
    [InlineData("name.")]
    [InlineData("name ")]
    [InlineData("name\0")]
    public void EveryIdMustNameOneUiFolder(string? id)
    {
        var encoded = JsonSerializer.Serialize(id);
        foreach (var set in new[] { $$"""{"id":{{encoded}}}""", $$"""{"id":"form","tasks":[{{encoded}}]}""" })
        {
            var files = Documents();
            files["layout-sets.json"] = Encoding.UTF8.GetBytes($$"""{"sets":[{{set}}]}""");
            var plan = Plan(files);
            Assert.Empty(plan.Edits);
            Assert.Equal("layouts.invalidMapping", Assert.Single(plan.Findings).Code);
        }
    }

    [Theory]
    [InlineData("""{"sets":[{"id":"missing","tasks":["A"]}]}""", "layouts.missingFolder")]
    [InlineData("""{"sets":[{"id":"form","tasks":["A","a"]}]}""", "layouts.duplicateDestination")]
    [InlineData("""{"sets":[{"id":"form","tasks":["A"]},{"id":"form","tasks":["B"]}]}""", "layouts.duplicateLayoutSet")]
    [InlineData("""{"sets":[{"id":"form","tasks":["A"]},{"id":"A","tasks":["B"]}]}""", "layouts.sourceOverwrite")]
    public void UnresolvedMappingsCannotRetireTheOriginalDocuments(string mapping, string code)
    {
        var files = Documents();
        files["layout-sets.json"] = Encoding.UTF8.GetBytes(mapping);
        var plan = Plan(files);
        Assert.Empty(plan.Edits);
        Assert.Equal(0, plan.DeletedSourceFolderCount);
        var finding = Assert.Single(plan.Findings);
        Assert.Equal(code, finding.Code);
        Assert.Equal(UpgradeFindingKind.Manual, finding.Kind);

        Assert.All(
            finding.Evidence,
            e =>
            {
                Assert.Equal(AppPaths.LayoutSets, e.Path.Value);
                Assert.False(string.IsNullOrEmpty(e.Symbol));
            }
        );
    }

    [Theory]
    [InlineData("settings.json")]
    [InlineData("form/settings.json")]
    [InlineData("B/SETTINGS.JSON")]
    [InlineData("A/Settings.json/child")]
    public void ExistingNamesCannotAliasTheNewSettings(string path)
    {
        var files = Documents();
        files[path] = "{}"u8.ToArray();
        var plan = Plan(files);
        Assert.Empty(plan.Edits);
        Assert.Single(plan.Findings);
    }

    [Theory]
    [InlineData("B/Settings.json")]
    [InlineData("B/assets/file.bin")]
    [InlineData("B/layouts/Extra.json")]
    public void APartialCopyCannotDiscardUnknownContentOnEitherSide(string path)
    {
        var files = Documents();
        files[path] = """{"custom":42}"""u8.ToArray();
        var plan = Plan(files);
        Assert.Empty(plan.Edits);
        var finding = Assert.Single(plan.Findings);
        Assert.Equal(
            path == "B/Settings.json" ? "layouts.settingsConflict" : "layouts.conflictingFolders",
            finding.Code
        );
        Assert.Contains("'B'", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResumedDestinationWithUserAddedDefaultDataType_RetiresLegacyMapping()
    {
        var metadata = FormsApplicationMetadata.Parse(
            """{"dataTypes":[{"id":"model","appLogic":{"classRef":"App.Model"}}]}"""
        );
        var process = FormsProcess.Parse(
            """
            <definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL"
                         xmlns:altinn="http://altinn.no/process">
              <process id="Process">
                <task id="Task_1">
                  <extensionElements><altinn:taskExtension><altinn:taskType>data</altinn:taskType></altinn:taskExtension></extensionElements>
                </task>
              </process>
            </definitions>
            """
        );
        var bindings = V9UiBindings.From(
            AppPath.Parse(AppPaths.Metadata),
            metadata,
            AppPath.Parse(AppPaths.Process),
            process
        );
        var layoutSets = """{"sets":[{"id":"form","tasks":["Task_1"]}]}"""u8.ToArray();
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["form/layouts/Page.json"] = """{"data":{"layout":[]}}"""u8.ToArray(),
            ["form/Settings.json"] = """{"pages":{"order":["Page"]}}"""u8.ToArray(),
            ["Task_1/layouts/Page.json"] = """{"data":{"layout":[]}}"""u8.ToArray(),
            ["Task_1/Settings.json"] =
                "{\r\n  \"defaultDataType\": \"model\",\r\n  \"pages\": { \"order\": [\"Page\"] }\r\n}"u8.ToArray(),
        };

        var plan = LayoutSetMigration.Plan(files, bindings, layoutSets);

        Assert.Empty(plan.Findings);
        Assert.True(plan.LayoutSetsDeleted);
        Assert.DoesNotContain(plan.Edits, edit => edit.Path.Value == "Task_1/Settings.json");

        files["Task_1/Settings.json"] = """{"DefaultDataType":"model","pages":{"order":["Page"]}}"""u8.ToArray();
        var pascalCase = LayoutSetMigration.Plan(files, bindings, layoutSets);

        Assert.Empty(pascalCase.Findings);
        Assert.True(pascalCase.LayoutSetsDeleted);
        Assert.DoesNotContain(pascalCase.Edits, edit => edit.Path.Value == "Task_1/Settings.json");

        files["Task_1/Settings.json"] = """{"defaultDataType":"bogus","pages":{"order":["Page"]}}"""u8.ToArray();
        var invalid = LayoutSetMigration.Plan(files, bindings, layoutSets);

        Assert.False(invalid.LayoutSetsDeleted);
        var finding = Assert.Single(invalid.Findings);
        Assert.Equal("layouts.undeclaredDataType", finding.Code);
        Assert.Contains("'bogus'", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SubformWithoutDataTypeRequiresBindingBeforeRetiringMapping()
    {
        var metadata = FormsApplicationMetadata.Parse(
            """{"dataTypes":[{"id":"subform-model","appLogic":{"classRef":"App.Subform"}}]}"""
        );
        var bindings = V9UiBindings.From(AppPath.Parse(AppPaths.Metadata), metadata, null, null);
        var layoutSets = """{"sets":[{"id":"sub","type":"subform"}]}"""u8.ToArray();
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["sub/layouts/Page.json"] = """{"data":{"layout":[]}}"""u8.ToArray(),
        };

        var missing = LayoutSetMigration.Plan(files, bindings, layoutSets);

        Assert.False(missing.LayoutSetsDeleted);
        var finding = Assert.Single(missing.Findings);
        Assert.Equal("layouts.missingDataType", finding.Code);

        files["sub/Settings.json"] = """{"defaultDataType":"subform-model","type":"subform"}"""u8.ToArray();
        var resolved = LayoutSetMigration.Plan(files, bindings, layoutSets);

        Assert.Empty(resolved.Findings);
        Assert.True(resolved.LayoutSetsDeleted);
    }

    [Theory]
    [InlineData("bin")]
    [InlineData("obj")]
    public void TaskFoldersNamedBinOrObjAreAllowedUnderUi(string taskId)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["layout-sets.json"] = Encoding.UTF8.GetBytes(
                $$"""{"sets":[{"id":"form","dataType":"model","tasks":["{{taskId}}"]}]}"""
            ),
            ["form/layouts/Page.json"] = """{"data":{"layout":[]}}"""u8.ToArray(),
        };

        var plan = Plan(files);

        Assert.Empty(plan.Findings);
        Assert.True(plan.LayoutSetsDeleted);
        Assert.Contains(plan.Edits, edit => edit.Path.Value == $"{taskId}/Settings.json");
    }
}
