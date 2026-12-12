using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class ComponentFormPropertiesMigrationTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task RemovesOnlyRequiredFlagsThatAgreeWithTheMinimum()
    {
        _app.Write(
            "ui/Task_1/layouts/form.json",
            """
            {
              "data": {
                "layout": [
                  { "id": "optional", "type": "FileUpload", "required": false },
                  { "id": "optional-zero", "type": "FileUploadWithTag", "required": false, "minNumberOfAttachments": 0 },
                  { "id": "required", "type": "FileUpload", "required": true },
                  { "id": "required-two", "type": "FileUpload", "required": true, "minNumberOfAttachments": 2 }
                ]
              }
            }
            """
        );

        var result = await _app.ApplyLayouts(ComponentFormPropertiesMigration.Apply);
        var root = Assert.IsType<JsonObject>(JsonNode.Parse(_app.Read("ui/Task_1/layouts/form.json")));
        var data = Assert.IsType<JsonObject>(root["data"]);
        var components = Assert.IsType<JsonArray>(data["layout"]);

        Assert.Equal(1, result.FilesChanged);
        Assert.Equal(3, result.PropertiesRemoved);
        Assert.Contains("default", Assert.Single(result.Report.Todos), StringComparison.Ordinal);
        Assert.Null(components[0]?["required"]);
        Assert.Null(components[1]?["required"]);
        Assert.Null(components[3]?["required"]);
        var required = Assert.IsType<JsonObject>(components[2]);
        var requiredTwo = Assert.IsType<JsonObject>(components[3]);
        Assert.True(required["required"]?.GetValue<bool>());
        Assert.Null(required["minNumberOfAttachments"]);
        Assert.Equal(2, Assert.IsAssignableFrom<JsonValue>(requiredTwo["minNumberOfAttachments"]).GetValue<int>());

        var secondResult = await _app.ApplyLayouts(ComponentFormPropertiesMigration.Apply);
        Assert.Equal(0, secondResult.FilesChanged);
        Assert.Equal(0, secondResult.PropertiesRemoved);
        Assert.Equal(result.Report.Todos, secondResult.Report.Todos);
    }

    [Theory]
    [InlineData("FileUpload", "minNumberOfAttachments", "false", "2")]
    [InlineData("FileUpload", "minNumberOfAttachments", "true", "0")]
    [InlineData("FileUploadWithTag", "minNumberOfAttachments", "false", "1")]
    [InlineData("FileUploadWithTag", "minNumberOfAttachments", "true", "0")]
    [InlineData("RepeatingGroup", "minCount", "false", "2")]
    [InlineData("RepeatingGroup", "minCount", "true", "0")]
    [InlineData("FileUpload", "minNumberOfAttachments", "true", """["dataModel", "minimum"]""")]
    [InlineData("RepeatingGroup", "minCount", """["equals", 1, 1]""", "1")]
    public async Task KeepsBothValuesAndReportsTheSameConflictUntilReconciled(
        string type,
        string property,
        string required,
        string minimum
    )
    {
        const string file = "ui/Task_1/layouts/form.json";
        var before = $$"""
            { "data": { "layout": [
              { "id": "item", "type": "{{type}}", "required": {{required}}, "{{property}}": {{minimum}} }
            ] } }
            """;
        _app.Write(file, before);

        var first = await _app.ApplyLayouts(ComponentFormPropertiesMigration.Apply);
        var second = await _app.ApplyLayouts(ComponentFormPropertiesMigration.Apply);

        Assert.Equal(before, _app.Read(file));
        Assert.Equal(0, first.FilesChanged);
        Assert.Equal(0, first.PropertiesRemoved);
        Assert.Equal(0, second.FilesChanged);
        Assert.Equal(first.Report.Todos, second.Report.Todos);
        var finding = Assert.Single(first.Report.Findings);
        Assert.Equal("layouts.minimum", finding.Code);
        Assert.Equal("App/" + file, Assert.Single(finding.Evidence).Path);
        var requirement = Assert.IsType<LayoutRequirement>(finding.Detail);
        Assert.Equal(type, requirement.Component.Type);
        Assert.Equal(property, requirement.Conflict.Property);
        Assert.Equal(requirement, Assert.Single(second.Report.Findings).Detail);
        var todo = Assert.Single(first.Report.Todos);
        Assert.Contains("form.json", todo, StringComparison.Ordinal);
        Assert.Contains("item", todo, StringComparison.Ordinal);
        Assert.Contains(property, todo, StringComparison.Ordinal);
        Assert.Contains("remove `required`", todo, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("5")]
    [InlineData("{}")]
    [InlineData("null")]
    public async Task KeepsBothConflictsWhenAnIdIsInvalid(string id)
    {
        _app.Write(
            "ui/Task_1/layouts/form.json",
            $$"""
            { "data": { "layout": [
              { "id": {{id}}, "type": "FileUpload", "required": false, "minNumberOfAttachments": 2 },
              { "id": "group", "type": "RepeatingGroup", "required": false, "minCount": 1 }
            ] } }
            """
        );

        var result = await _app.ApplyLayouts(ComponentFormPropertiesMigration.Apply);
        var root = Assert.IsType<JsonObject>(JsonNode.Parse(_app.Read("ui/Task_1/layouts/form.json")));
        var data = Assert.IsType<JsonObject>(root["data"]);
        var components = Assert.IsType<JsonArray>(data["layout"]);

        Assert.Equal(0, result.FilesChanged);
        Assert.Equal(0, result.PropertiesRemoved);
        Assert.All(components, component => Assert.False(component?["required"]?.GetValue<bool>()));
        var attachment = Assert.IsType<JsonObject>(components[0]);
        var group = Assert.IsType<JsonObject>(components[1]);
        Assert.Equal(2, Assert.IsAssignableFrom<JsonValue>(attachment["minNumberOfAttachments"]).GetValue<int>());
        Assert.Equal(1, Assert.IsAssignableFrom<JsonValue>(group["minCount"]).GetValue<int>());
        Assert.Equal(2, result.Report.Todos.Count);
        Assert.Contains("<missing id>", result.Report.Todos[0], StringComparison.Ordinal);
        Assert.Contains("group", result.Report.Todos[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeavesSupportedPropertiesUntouched()
    {
        const string before = """
            { "data": { "layout": [
              { "id": "name", "type": "Input", "required": true, "readOnly": true },
              { "id": "list", "type": "List", "required": true },
              { "id": "attachment", "type": "FileUpload", "readOnly": true },
              { "id": "tagged-attachment", "type": "FileUploadWithTag", "readOnly": true }
            ] } }
            """;
        _app.Write("ui/Task_1/layouts/form.json", before);

        var result = await _app.ApplyLayouts(ComponentFormPropertiesMigration.Apply);

        Assert.Equal(before, _app.Read("ui/Task_1/layouts/form.json"));
        Assert.Equal(0, result.FilesChanged);
        Assert.Empty(result.Report.Messages);
    }

    [Fact]
    public async Task KeepsRequiredRepeatingGroupWithAnImplicitZeroMinimum()
    {
        _app.Write(
            "ui/Task_1/layouts/form.json",
            """
            { "data": { "layout": [
              { "id": "required-group", "type": "RepeatingGroup", "required": true },
              { "id": "optional-group", "type": "RepeatingGroup", "required": false, "minCount": 0 }
            ] } }
            """
        );

        var result = await _app.ApplyLayouts(ComponentFormPropertiesMigration.Apply);
        var root = Assert.IsType<JsonObject>(JsonNode.Parse(_app.Read("ui/Task_1/layouts/form.json")));
        var data = Assert.IsType<JsonObject>(root["data"]);
        var components = Assert.IsType<JsonArray>(data["layout"]);
        var requiredGroup = Assert.IsType<JsonObject>(components[0]);
        var optionalGroup = Assert.IsType<JsonObject>(components[1]);

        Assert.Equal(1, result.PropertiesRemoved);
        Assert.Null(requiredGroup["minCount"]);
        Assert.True(requiredGroup["required"]?.GetValue<bool>());
        Assert.Null(optionalGroup["required"]);
        Assert.Single(result.Report.Todos);
    }

    [Fact]
    public async Task RemovesRequiredFromKnownUnsupportedComponentsWithoutTodo()
    {
        WriteSubformMinimum(1);
        _app.Write(
            "ui/Task_1/layouts/form.json",
            """
            { "data": { "layout": [
              { "id": "optional-group", "type": "Group", "required": false },
              { "id": "required-accordion", "type": "Accordion", "required": true },
              { "id": "required-add-to-list", "type": "AddToList", "required": true },
              { "id": "required-table", "type": "SimpleTable", "required": true },
              { "id": "required-subform", "type": "Subform", "layoutSet": "moped-subform", "required": true }
            ] } }
            """
        );

        var result = await _app.ApplyLayouts(ComponentFormPropertiesMigration.Apply);
        var root = Assert.IsType<JsonObject>(JsonNode.Parse(_app.Read("ui/Task_1/layouts/form.json")));
        var data = Assert.IsType<JsonObject>(root["data"]);
        var components = Assert.IsType<JsonArray>(data["layout"]);
        var optionalGroup = Assert.IsType<JsonObject>(components[0]);
        var requiredAccordion = Assert.IsType<JsonObject>(components[1]);
        var requiredAddToList = Assert.IsType<JsonObject>(components[2]);
        var requiredTable = Assert.IsType<JsonObject>(components[3]);
        var requiredSubform = Assert.IsType<JsonObject>(components[4]);

        Assert.Equal(5, result.PropertiesRemoved);
        Assert.Null(optionalGroup["required"]);
        Assert.Null(requiredAccordion["required"]);
        Assert.Null(requiredAddToList["required"]);
        Assert.Null(requiredTable["required"]);
        Assert.Null(requiredSubform["required"]);
        Assert.Empty(result.Report.Warnings);
        Assert.Empty(result.Report.Todos);
    }

    [Fact]
    public async Task RemovesMalformedRequiredButKeepsAValidFlagWhenTheMinimumIsUnreadable()
    {
        _app.Write(
            "ui/Task_1/layouts/form.json",
            """
            { "data": { "layout": [
              { "id": "invalid-required", "type": "FileUpload", "required": 1 },
              { "id": "invalid-minimum", "type": "FileUpload", "required": true, "minNumberOfAttachments": "two" }
            ] } }
            """
        );

        var result = await _app.ApplyLayouts(ComponentFormPropertiesMigration.Apply);

        var root = Assert.IsType<JsonObject>(JsonNode.Parse(_app.Read("ui/Task_1/layouts/form.json")));
        var data = Assert.IsType<JsonObject>(root["data"]);
        var components = Assert.IsType<JsonArray>(data["layout"]);
        var invalidRequired = Assert.IsType<JsonObject>(components[0]);
        var invalidMinimum = Assert.IsType<JsonObject>(components[1]);

        Assert.Null(invalidRequired["required"]);
        Assert.True(invalidMinimum["required"]?.GetValue<bool>());
        Assert.Equal(
            "two",
            Assert.IsAssignableFrom<JsonValue>(invalidMinimum["minNumberOfAttachments"]).GetValue<string>()
        );
        Assert.Contains("invalid-minimum", Assert.Single(result.Report.Todos), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeavesUnknownComponentTypeUntouched()
    {
        const string before = """
            { "data": { "layout": [
              { "id": "third-party", "type": "ExtensionComponent", "required": true, "readOnly": true }
            ] } }
            """;
        _app.Write("ui/Task_1/layouts/form.json", before);

        var result = await _app.ApplyLayouts(ComponentFormPropertiesMigration.Apply);

        Assert.Equal(before, _app.Read("ui/Task_1/layouts/form.json"));
        Assert.Equal(0, result.FilesChanged);
        Assert.Empty(result.Report.Messages);
    }

    [Theory]
    [InlineData("AddToList", "true", 2)]
    [InlineData("List", "false", 1)]
    [InlineData("SimpleTable", "[\"equals\", 1, 1]", 2)]
    [InlineData("Subform", "null", 2)]
    public async Task RemovesUnsupportedReadOnlyAndOnlyUnsupportedRequired(
        string type,
        string readOnly,
        int propertiesRemoved
    )
    {
        if (type == "Subform")
            WriteSubformMinimum(1);
        _app.Write(
            "ui/Task_1/layouts/form.json",
            $$"""
            { "data": { "layout": [
              { "id": "component", "type": "{{type}}", "layoutSet": "moped-subform", "required": true, "readOnly": {{readOnly}} }
            ] } }
            """
        );

        var result = await _app.ApplyLayouts(ComponentFormPropertiesMigration.Apply);
        var root = Assert.IsType<JsonObject>(JsonNode.Parse(_app.Read("ui/Task_1/layouts/form.json")));
        var data = Assert.IsType<JsonObject>(root["data"]);
        var components = Assert.IsType<JsonArray>(data["layout"]);
        var component = Assert.IsType<JsonObject>(components[0]);

        Assert.Equal(1, result.FilesChanged);
        Assert.Equal(propertiesRemoved, result.PropertiesRemoved);
        Assert.False(component.ContainsKey("readOnly"));
        if (type == "List")
            Assert.True(Assert.IsAssignableFrom<JsonValue>(component["required"]).GetValue<bool>());
        else
            Assert.False(component.ContainsKey("required"));
        Assert.Empty(result.Report.Messages);

        var secondResult = await _app.ApplyLayouts(ComponentFormPropertiesMigration.Apply);
        Assert.Equal(0, secondResult.FilesChanged);
        Assert.Equal(0, secondResult.PropertiesRemoved);
        Assert.Empty(secondResult.Report.Messages);
    }

    [Theory]
    [InlineData("false", 2, true)]
    [InlineData("true", 0, true)]
    [InlineData("true", 2, false)]
    [InlineData("false", 0, false)]
    public async Task RemovesSubformRequiredOnlyWhenItAgreesWithMetadata(string required, int minimum, bool hasConflict)
    {
        WriteSubformMinimum(minimum);
        var metadataBefore = _app.Read("config/applicationmetadata.json");
        var settingsBefore = _app.Read("ui/moped-subform/Settings.json");
        _app.Write(
            "ui/Task_1/layouts/form.json",
            $$"""
            { "data": { "layout": [
              { "id": "mopeds", "type": "Subform", "layoutSet": "moped-subform", "required": {{required}} }
            ] } }
            """
        );

        var result = await _app.ApplyLayouts(ComponentFormPropertiesMigration.Apply);
        var root = Assert.IsType<JsonObject>(JsonNode.Parse(_app.Read("ui/Task_1/layouts/form.json")));
        var data = Assert.IsType<JsonObject>(root["data"]);
        var components = Assert.IsType<JsonArray>(data["layout"]);
        var component = Assert.IsType<JsonObject>(components[0]);

        Assert.Equal(hasConflict ? 0 : 1, result.PropertiesRemoved);
        Assert.Equal(hasConflict, component.ContainsKey("required"));
        Assert.Equal(metadataBefore, _app.Read("config/applicationmetadata.json"));
        Assert.Equal(settingsBefore, _app.Read("ui/moped-subform/Settings.json"));
        Assert.Empty(result.Report.Warnings);
        if (hasConflict)
        {
            var todo = Assert.Single(result.Report.Todos);
            Assert.Contains("form.json", todo, StringComparison.Ordinal);
            Assert.Contains("mopeds", todo, StringComparison.Ordinal);
            Assert.Contains("moped", todo, StringComparison.Ordinal);
            Assert.Contains("config/applicationmetadata.json", todo, StringComparison.Ordinal);
            Assert.Contains("minCount", todo, StringComparison.Ordinal);
        }
        else
            Assert.Empty(result.Report.Todos);

        var secondResult = await _app.ApplyLayouts(ComponentFormPropertiesMigration.Apply);
        Assert.Equal(0, secondResult.FilesChanged);
        Assert.Equal(result.Report.Todos, secondResult.Report.Todos);
    }

    [Theory]
    [InlineData("ui/moped-subform/Settings.json", null)]
    [InlineData("ui/moped-subform/Settings.json", "{}")]
    [InlineData("ui/moped-subform/Settings.json", """{"DefaultDataType":"other","defaultDataType":"moped"}""")]
    [InlineData("ui/moped-subform/Settings.json", "{")]
    [InlineData("config/applicationmetadata.json", null)]
    [InlineData("config/applicationmetadata.json", "{")]
    [InlineData("config/applicationmetadata.json", "{\"dataTypes\":[{\"id\":\"other\",\"minCount\":1}]}")]
    [InlineData("config/applicationmetadata.json", "{\"dataTypes\":[{\"id\":\"moped\"}]}")]
    [InlineData("config/applicationmetadata.json", "{\"dataTypes\":[{\"id\":\"moped\",\"minCount\":\"two\"}]}")]
    public async Task ReportsUnresolvedSubformMinimumWithoutBlockingCleanup(string path, string? content)
    {
        WriteSubformMinimum(1);
        if (content is null)
            File.Delete(Path.Combine(_app.Root, "App", path));
        else
            _app.Write(path, content);
        _app.Write(
            "ui/Task_1/layouts/form.json",
            """
            { "data": { "layout": [
              { "id": "mopeds", "type": "Subform", "layoutSet": "moped-subform", "required": true, "readOnly": true },
              { "id": "group", "type": "Group", "required": false }
            ] } }
            """
        );

        var result = await _app.ApplyLayouts(ComponentFormPropertiesMigration.Apply);
        var root = Assert.IsType<JsonObject>(JsonNode.Parse(_app.Read("ui/Task_1/layouts/form.json")));
        var data = Assert.IsType<JsonObject>(root["data"]);
        var components = Assert.IsType<JsonArray>(data["layout"]);

        Assert.Equal(2, result.PropertiesRemoved);
        Assert.True(components[0]?["required"]?.GetValue<bool>());
        Assert.False(Assert.IsType<JsonObject>(components[1]).ContainsKey("required"));
        Assert.False(Assert.IsType<JsonObject>(components[0]).ContainsKey("readOnly"));
        var todo = Assert.Single(result.Report.Todos);
        Assert.Contains("mopeds", todo, StringComparison.Ordinal);
        Assert.Contains("could not resolve", todo, StringComparison.Ordinal);
        Assert.Contains("minCount", todo, StringComparison.Ordinal);
        if (content is null)
            Assert.False(File.Exists(Path.Combine(_app.Root, "App", path)));
        else
            Assert.Equal(content, _app.Read(path));
    }

    [Fact]
    public async Task PreservesCommentsWhileRemovingRequired()
    {
        _app.Write(
            "ui/Task_1/layouts/form.json",
            """
            { "data": { "layout": [
              // Keep this explanation.
              { "id": "attachment", "type": "FileUpload", "required": false }
            ] } }
            """
        );

        var result = await _app.ApplyLayouts(ComponentFormPropertiesMigration.Apply);
        var updated = _app.Read("ui/Task_1/layouts/form.json");

        Assert.Equal(1, result.PropertiesRemoved);
        Assert.Contains("// Keep this explanation.", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("required", updated, StringComparison.Ordinal);
        Assert.Empty(result.Report.Messages);
    }

    private void WriteSubformMinimum(int minimum)
    {
        _app.Write("ui/moped-subform/Settings.json", """{ "defaultDataType": "moped" }""");
        _app.Write(
            "config/applicationmetadata.json",
            $$"""{ "dataTypes": [{ "id": "moped", "minCount": {{minimum}}, "maxCount": 3 }] }"""
        );
    }
}
