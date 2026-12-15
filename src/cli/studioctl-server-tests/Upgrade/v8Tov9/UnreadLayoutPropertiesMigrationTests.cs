using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class UnreadLayoutPropertiesMigrationTests : IDisposable
{
    private const string LayoutPath = "ui/Task_1/layouts/Side1.json";

    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private async Task<UnreadLayoutPropertiesMigrationResult> Migrate(string page)
    {
        _app.Write(LayoutPath, page);
        return await _app.ApplyLayouts(UnreadLayoutPropertiesMigration.Apply);
    }

    private string Component(string id) =>
        Assert
            .IsType<JsonArray>(JsonNode.Parse(_app.Read(LayoutPath))?["data"]?["layout"])
            .Single(c => c?["id"]?.GetValue<string>() == id)
            ?.ToJsonString()
        ?? "";

    [Fact]
    public async Task RemovesAutocompleteWhereTheComponentDoesNotTakeIt()
    {
        await Migrate(
            """
            { "data": { "layout": [
              { "id": "country", "type": "Dropdown", "optionsId": "countries", "autocomplete": "country" },
              { "id": "name", "type": "Input", "autocomplete": "name" }
            ] } }
            """
        );

        Assert.Equal("""{"id":"country","type":"Dropdown","optionsId":"countries"}""", Component("country"));
        Assert.Equal("""{"id":"name","type":"Input","autocomplete":"name"}""", Component("name"));
    }

    [Fact]
    public async Task RemovesIsCompactFromSummary2OverridesAndKeepsItOnTheSummary()
    {
        await Migrate(
            """
            { "data": { "layout": [
              { "id": "s", "type": "Summary2", "isCompact": true, "target": { "type": "component", "id": "grid" },
                "overrides": [{ "componentId": "grid", "isCompact": true, "hideEmptyRows": true }] }
            ] } }
            """
        );

        Assert.Equal(
            """{"id":"s","type":"Summary2","isCompact":true,"target":{"type":"component","id":"grid"},"overrides":[{"componentId":"grid","hideEmptyRows":true}]}""",
            Component("s")
        );
    }

    [Fact]
    public async Task RemovesRepeatingGroupPropertiesFromAGroupThatCannotBeHidden()
    {
        var result = await Migrate(
            """
            { "data": { "layout": [
              { "id": "g", "type": "Group", "children": ["a"], "dataModelBindings": { "group": "Items" },
                "textResourceBindings": { "title": "t", "add_button_full": "add" } },
              { "id": "a", "type": "Input" }
            ] } }
            """
        );

        Assert.Equal(
            """{"id":"g","type":"Group","children":["a"],"textResourceBindings":{"title":"t"}}""",
            Component("g")
        );
        Assert.Empty(result.Report.Findings);
    }

    [Theory]
    [InlineData(
        """{ "hidden": ["equals", 1, 1], "layout": [{ "id": "g", "type": "Group", "children": [], "dataModelBindings": { "group": "Items" } }] }"""
    )]
    [InlineData(
        """{ "layout": [{ "id": "g", "type": "Group", "children": [], "hidden": true, "dataModelBindings": { "group": "Items" } }] }"""
    )]
    [InlineData(
        """{ "layout": [{ "id": "outer", "type": "Group", "hidden": true, "children": ["g"] }, { "id": "g", "type": "Group", "children": [], "dataModelBindings": { "group": "Items" } }] }"""
    )]
    [InlineData(
        """{ "layout": [{ "id": "t", "type": "Tabs", "hidden": true, "tabs": [{ "id": "t1", "title": "x", "children": ["g"] }] }, { "id": "g", "type": "Group", "children": [], "dataModelBindings": { "group": "Items" } }] }"""
    )]
    [InlineData(
        """{ "layout": [{ "id": "c", "type": "Cards", "hidden": true, "cards": [{ "children": ["g"] }] }, { "id": "g", "type": "Group", "children": [], "dataModelBindings": { "group": "Items" } }] }"""
    )]
    [InlineData(
        """{ "layout": [{ "id": "grid", "type": "Grid", "hidden": true, "rows": [{ "cells": [{ "component": "g" }] }] }, { "id": "g", "type": "Group", "children": [], "dataModelBindings": { "group": "Items" } }] }"""
    )]
    public async Task KeepsTheBindingsOfAGroupThatCanBeHiddenAndWarns(string data)
    {
        var result = await Migrate($$"""{ "data": {{data}} }""");

        Assert.Contains("\"dataModelBindings\"", Component("g"), StringComparison.Ordinal);
        Assert.Contains("the group g", Assert.Single(result.Report.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeavesAGroupThatRepeats()
    {
        const string group =
            """{"id":"g","type":"Group","maxCount":5,"children":[],"dataModelBindings":{"group":"Items"},"textResourceBindings":{"add_button_full":"add"}}""";
        var result = await Migrate($$"""{ "data": { "layout": [{{group}}] } }""");

        Assert.Equal(0, result.PropertiesRemoved);
        Assert.Equal(group, Component("g"));
    }

    [Fact]
    public async Task ChangesNothingTheSecondTime()
    {
        await Migrate("""{ "data": { "layout": [{ "id": "d", "type": "Dropdown", "autocomplete": "x" }] } }""");
        var second = await _app.ApplyLayouts(UnreadLayoutPropertiesMigration.Apply);

        Assert.Equal(0, second.FilesChanged);
    }
}
