using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class NullLayoutPropertyMigrationTests : IDisposable
{
    private const string LayoutPath = "ui/Task_1/layouts/Side1.json";

    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private JsonObject Layout() => Assert.IsType<JsonObject>(JsonNode.Parse(_app.Read(LayoutPath)));

    private JsonObject Component(string id) =>
        Assert.IsType<JsonObject>(
            Assert.IsType<JsonArray>(Layout()["data"]?["layout"]).Single(c => c?["id"]?.GetValue<string>() == id)
        );

    [Fact]
    public async Task RemovesNullComponentPropertiesAndKeepsNullInExpressions()
    {
        _app.Write(
            LayoutPath,
            """
            {
              "data": {
                "hidden": null,
                "layout": [
                  {
                    "id": "name",
                    "type": "Input",
                    "hidden": null,
                    "required": null,
                    "readOnly": ["equals", ["component", "other"], null],
                    "textResourceBindings": { "title": "name.title", "description": null }
                  },
                  {
                    "id": "choice",
                    "type": "RadioButtons",
                    "options": [
                      { "value": null, "label": "none", "description": null, "helpText": null },
                      { "value": "a", "label": "a" }
                    ]
                  }
                ]
              }
            }
            """
        );

        var result = await _app.ApplyLayouts(NullLayoutPropertyMigration.Apply);

        Assert.Equal(5, result.Changes);
        var name = Component("name");
        Assert.False(name.ContainsKey("hidden"));
        Assert.False(name.ContainsKey("required"));
        Assert.Equal("""["equals",["component","other"],null]""", name["readOnly"]?.ToJsonString());
        Assert.Equal("""{"title":"name.title"}""", name["textResourceBindings"]?.ToJsonString());
        var option = Assert.IsType<JsonObject>(Component("choice")["options"]?[0]);
        Assert.Equal("""{"value":null,"label":"none"}""", option.ToJsonString());
        var page = Assert.IsType<JsonObject>(Layout()["data"]);
        Assert.True(page.ContainsKey("hidden"));
    }

    [Fact]
    public async Task EmptiesAGridCellWithANullComponentAndKeepsANullCell()
    {
        _app.Write(
            LayoutPath,
            """
            {
              "data": {
                "layout": [
                  {
                    "id": "grid",
                    "type": "Grid",
                    "rows": [
                      { "header": true, "cells": [{ "text": "a" }, null] },
                      { "cells": [{ "component": "field" }, { "component": null }] }
                    ]
                  },
                  {
                    "id": "group",
                    "type": "RepeatingGroup",
                    "children": [],
                    "rowsAfter": [{ "cells": [{ "text": null }, null] }]
                  }
                ]
              }
            }
            """
        );

        var result = await _app.ApplyLayouts(NullLayoutPropertyMigration.Apply);

        Assert.Equal(2, result.Changes);
        Assert.Equal(
            """[{"header":true,"cells":[{"text":"a"},null]},{"cells":[{"component":"field"},{}]}]""",
            Component("grid")["rows"]?.ToJsonString()
        );
        Assert.Equal("""[{"cells":[{},null]}]""", Component("group")["rowsAfter"]?.ToJsonString());
    }

    [Fact]
    public async Task TurnsANullHiddenInASummary2OverrideIntoFalse()
    {
        _app.Write(
            LayoutPath,
            """
            {
              "data": {
                "layout": [
                  {
                    "id": "summary",
                    "type": "Summary2",
                    "overrides": [
                      { "componentType": "Input", "hidden": true },
                      { "componentId": "name", "hidden": null },
                      { "pageId": "Side2", "hidden": null }
                    ]
                  }
                ]
              }
            }
            """
        );

        var result = await _app.ApplyLayouts(NullLayoutPropertyMigration.Apply);

        Assert.Equal(2, result.Changes);
        Assert.Equal(
            """[{"componentType":"Input","hidden":true},{"componentId":"name","hidden":false},{"pageId":"Side2","hidden":false}]""",
            Component("summary")["overrides"]?.ToJsonString()
        );
    }

    [Fact]
    public async Task RemovesNullPropertiesInEveryArrayOfObjects()
    {
        _app.Write(
            LayoutPath,
            """
            {
              "data": {
                "layout": [
                  {
                    "id": "summary",
                    "type": "Summary2",
                    "overrides": [{ "componentId": "name", "emptyFieldText": null }, { "pageId": "Side2", "emptyFieldText": null }]
                  },
                  {
                    "id": "tabs",
                    "type": "Tabs",
                    "tabs": [{ "id": "tab1", "title": "tab1.title", "icon": null, "children": ["name"] }]
                  },
                  {
                    "id": "cards",
                    "type": "Cards",
                    "cards": [{ "title": "card.title", "media": null, "children": ["name"] }]
                  }
                ]
              }
            }
            """
        );

        var result = await _app.ApplyLayouts(NullLayoutPropertyMigration.Apply);

        Assert.Equal(4, result.Changes);
        Assert.Equal(
            """[{"componentId":"name"},{"pageId":"Side2"}]""",
            Component("summary")["overrides"]?.ToJsonString()
        );
        Assert.Equal(
            """[{"id":"tab1","title":"tab1.title","children":["name"]}]""",
            Component("tabs")["tabs"]?.ToJsonString()
        );
        Assert.Equal("""[{"title":"card.title","children":["name"]}]""", Component("cards")["cards"]?.ToJsonString());
    }

    [Fact]
    public async Task KeepsNullInNestedExpressions()
    {
        const string hidden =
            """["or",["equals",["dataModel","a"],null],["if",["equals",["component","b"],null],true,"else",null]]""";
        _app.Write(
            LayoutPath,
            $$"""{ "data": { "layout": [{ "id": "a", "type": "Input", "hidden": {{hidden}} }] } }"""
        );

        var result = await _app.ApplyLayouts(NullLayoutPropertyMigration.Apply);

        Assert.Equal(0, result.Changes);
        Assert.Equal(hidden, Component("a")["hidden"]?.ToJsonString());
    }

    [Fact]
    public async Task KeepsNullInPropertiesACustomComponentPassesOn()
    {
        _app.Write(
            LayoutPath,
            """
            {
              "data": {
                "layout": [
                  {
                    "id": "custom",
                    "type": "Custom",
                    "tagName": "my-element",
                    "hidden": null,
                    "textResourceBindings": { "title": "custom.title", "description": null },
                    "myValue": null,
                    "mySettings": { "limit": null, "items": [{ "label": null }] }
                  }
                ]
              }
            }
            """
        );

        var result = await _app.ApplyLayouts(NullLayoutPropertyMigration.Apply);

        Assert.Equal(2, result.Changes);
        var custom = Component("custom");
        Assert.False(custom.ContainsKey("hidden"));
        Assert.Equal("""{"title":"custom.title"}""", custom["textResourceBindings"]?.ToJsonString());
        Assert.True(custom.ContainsKey("myValue"));
        Assert.Equal("""{"limit":null,"items":[{"label":null}]}""", custom["mySettings"]?.ToJsonString());
    }

    [Fact]
    public async Task ChangesNothingTheSecondTime()
    {
        _app.Write(LayoutPath, """{ "data": { "layout": [{ "id": "a", "type": "Alert", "hidden": null }] } }""");

        await _app.ApplyLayouts(NullLayoutPropertyMigration.Apply);
        var second = await _app.ApplyLayouts(NullLayoutPropertyMigration.Apply);

        Assert.Equal(0, second.FilesChanged);
        Assert.Equal(0, second.Changes);
    }
}
