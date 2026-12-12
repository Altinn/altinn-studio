using System.Text;
using System.Text.Json;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.LayoutSetsMigration;

namespace Altinn.Studio.StudioctlServer.Upgrades.Tests.v8Tov9;

public sealed class LayoutSetMigrationTests
{
    private static readonly TaskBindings _bindings = new TaskBindingReader().Build();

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
        var plan = LayoutSetMigration.Plan(files, _bindings);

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
        var bytes = Assert.Single(plan.Edits, edit => edit.Path == "A/Settings.json").Proposed;
        Assert.Equal(Encoding.UTF8.GetBytes(expected.ReplaceLineEndings()), bytes);

        // A partial copy from a previous run can be completed using exactly the same representation.
        Assert.NotNull(bytes);
        files["A/Settings.json"] = bytes;
        var resumed = LayoutSetMigration.Plan(files, _bindings);
        Assert.Empty(resumed.Findings);
        Assert.DoesNotContain(resumed.Edits, edit => edit.Path == "A/Settings.json");
        Assert.True(resumed.LayoutSetsDeleted);
    }

    [Fact]
    public void SettingsWithCommentsRetainTheirPreambleAndOriginalText()
    {
        var files = Documents();
        files["form/Settings.json"] = [.. Encoding.UTF8.Preamble, .. files["form/Settings.json"]];
        var plan = LayoutSetMigration.Plan(files, _bindings);
        var settings = Assert.Single(plan.Edits, edit => edit.Path == "A/Settings.json").Proposed;
        Assert.NotNull(settings);
        Assert.True(settings.AsSpan().StartsWith("\uFEFF// custom\r\n"u8));
        Assert.Contains("\"unknown\" : \"A B\",\r\n", Encoding.UTF8.GetString(settings), StringComparison.Ordinal);
    }

    [Fact]
    public void OneBatchBindsAllCopiesPreservesUnrelatedBytesAndHasNoWorkOnReplay()
    {
        var files = Documents();
        var plan = LayoutSetMigration.Plan(files, _bindings);

        Assert.Empty(plan.Findings);
        Assert.Equal(2, plan.CopiedFolderCount);
        Assert.Equal("form", Assert.Single(plan.RetiredFolders));
        foreach (var (path, original) in Documents())
            Assert.Equal(original, files[path]);
        Assert.Distinct(plan.Edits.Select(edit => edit.Path));
        var result = new Dictionary<string, byte[]>(files, StringComparer.Ordinal);
        foreach (var edit in plan.Edits)
        {
            Assert.Equal(files.GetValueOrDefault(edit.Path), edit.Expected);
            if (edit.Proposed is null)
                Assert.True(result.Remove(edit.Path));
            else
                result[edit.Path] = edit.Proposed;
        }

        Assert.DoesNotContain(result.Keys, path => files.ContainsKey(path));
        foreach (var task in new[] { "A", "B" })
        {
            Assert.Equal(files["form/assets/file.bin"], result[$"{task}/assets/file.bin"]);
            Assert.Equal(files["form/layouts/Page.json"], result[$"{task}/layouts/Page.json"]);
            var settings = result[$"{task}/Settings.json"];
            Assert.IsType<TaskSettings.Unchanged>(
                TaskSettings.EnsureDefaultDataType(_bindings, task, "model", settings)
            );
            Assert.Contains("\"unknown\" : \"A B\",\r\n", Encoding.UTF8.GetString(settings), StringComparison.Ordinal);
        }
        using var global = JsonDocument.Parse(result["Settings.json"]);
        Assert.True(global.RootElement.GetProperty("compact").GetBoolean());
        Assert.Empty(LayoutSetMigration.Plan(result, _bindings).Edits);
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
        var plan = LayoutSetMigration.Plan(files, _bindings);

        Assert.Empty(plan.Edits);
        Assert.Empty(plan.RetiredFolders);
        var finding = Assert.Single(plan.Findings);
        Assert.Equal("layout.settings.conflict", finding.Code);
        Assert.Contains(finding.Evidence, e => e.Path == "App/ui/layout-sets.json");
        Assert.Contains(finding.Evidence, e => e.Path == "App/ui/Settings.json");
    }

    [Fact]
    public void EquivalentGlobalSettingsAreLeftByteForByte()
    {
        var files = Documents();
        files["Settings.json"] = "\uFEFF// keep\r\n{ \"compact\" : true, }\r\n"u8.ToArray();
        var plan = LayoutSetMigration.Plan(files, _bindings);

        Assert.Empty(plan.Findings);
        Assert.True(plan.LayoutSetsDeleted);
        Assert.DoesNotContain(plan.Edits, edit => edit.Path == "Settings.json");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("..")]
    [InlineData(".git")]
    [InlineData("bin")]
    [InlineData("obj")]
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
            var plan = LayoutSetMigration.Plan(files, _bindings);
            Assert.Empty(plan.Edits);
            Assert.Equal("layout.mapping.invalid", Assert.Single(plan.Findings).Code);
        }
    }

    [Theory]
    [InlineData("""{"sets":[{"id":"missing","tasks":["A"]}]}""", "restoreLayoutFolder")]
    [InlineData("""{"sets":[{"id":"form","tasks":["A","a"]}]}""", "resolveLayoutMapping")]
    [InlineData("""{"sets":[{"id":"form","tasks":["A"]},{"id":"form","tasks":["B"]}]}""", "deduplicateLayoutSet")]
    [InlineData("""{"sets":[{"id":"form","tasks":["A"]},{"id":"A","tasks":["B"]}]}""", "avoidSourceOverwrite")]
    public void UnresolvedMappingsCannotRetireTheOriginalDocuments(string mapping, string action)
    {
        var files = Documents();
        files["layout-sets.json"] = Encoding.UTF8.GetBytes(mapping);
        var plan = LayoutSetMigration.Plan(files, _bindings);
        Assert.Empty(plan.Edits);
        Assert.Empty(plan.RetiredFolders);
        var finding = Assert.Single(plan.Findings);
        Assert.Equal("task.defaultDataType.ambiguous", finding.Code);
        Assert.Equal(action, finding.ActionId);
        Assert.Equal(UpgradeDisposition.Manual, finding.Disposition);
        Assert.Null(finding.Title);
        Assert.Null(finding.Guidance);
        Assert.All(finding.Evidence, e => Assert.NotNull(e.Layout));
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
        var plan = LayoutSetMigration.Plan(files, _bindings);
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
        var plan = LayoutSetMigration.Plan(files, _bindings);
        Assert.Empty(plan.Edits);
        Assert.Equal("B", Assert.Single(plan.Findings).Subject);
    }
}
