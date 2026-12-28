using System.Collections.Immutable;
using System.Text.Json;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;
using Altinn.App.Core.Models.Layout.Components;
using Altinn.App.Core.Models.Layout.Components.Base;

namespace Altinn.App.Core.Tests.Models.Layout;

public class PageComponentParseTests
{
    private static PageComponent Parse(string components)
    {
        using var document = JsonDocument.Parse($$"""{ "data": { "layout": [{{components}}] } }""");
        return PageComponent.Parse(document.RootElement, "page", "layout");
    }

    private static JsonException ParseError(string components) => Assert.Throws<JsonException>(() => Parse(components));

    [Fact]
    public void NestedContainers_DeclaredBeforeOrAfterTheirChildren_AreBuilt()
    {
        var page = Parse(
            """
            { "id": "leaf", "type": "Input" },
            { "id": "outer", "type": "Group", "children": ["middle"] },
            { "id": "middle", "type": "Group", "children": ["inner"] },
            { "id": "inner", "type": "Group", "children": ["leaf"] }
            """
        );

        var outer = Assert.IsType<NonRepeatingGroupComponent>(Assert.Single(page.ChildComponents));
        var middle = Assert.IsType<NonRepeatingGroupComponent>(Assert.Single(outer.Children));
        var inner = Assert.IsType<NonRepeatingGroupComponent>(Assert.Single(middle.Children));
        Assert.Equal("leaf", Assert.Single(inner.Children).Id);
        Assert.Equal(["leaf", "outer", "middle", "inner"], page.AllComponents.Select(c => c.Id));
        Assert.Same(page.AllComponents[0], inner.Children[0]);
    }

    [Fact]
    public void MissingChild_Throws_WithLocation()
    {
        var error = ParseError("""{ "id": "group", "type": "Group", "children": ["missing"] }""");

        Assert.Equal("$.data.layout[0]", error.Path);
        Assert.Contains("Component \"group\" at $.data.layout[0] on page \"page\" in layout \"layout\"", error.Message);
        Assert.Contains("\"missing\"", error.Message);
        Assert.Contains("does not exist", error.Message);
    }

    [Fact]
    public void ChildClaimedByTwoParents_Throws()
    {
        var error = ParseError(
            """
            { "id": "child", "type": "Input" },
            { "id": "first", "type": "Group", "children": ["child"] },
            { "id": "second", "type": "Group", "children": ["child"] }
            """
        );

        Assert.Equal("$.data.layout[2]", error.Path);
        Assert.Contains("already been claimed by \"first\"", error.Message);
    }

    [Fact]
    public void ChildClaimedTwiceByOneParent_Throws()
    {
        var error = ParseError(
            """
            { "id": "child", "type": "Input" },
            { "id": "group", "type": "Group", "children": ["child", "child"] }
            """
        );

        Assert.Contains("claimed twice by group", error.Message);
    }

    [Fact]
    public void ComponentContainingItself_Throws()
    {
        var error = ParseError("""{ "id": "group", "type": "Group", "children": ["group"] }""");

        Assert.Contains("contains itself", error.Message);
    }

    [Fact]
    public void ContainersContainingEachOther_Throw()
    {
        var error = ParseError(
            """
            { "id": "a", "type": "Group", "children": ["b"] },
            { "id": "b", "type": "Group", "children": ["a"] }
            """
        );

        Assert.Contains("contains itself", error.Message);
    }

    [Fact]
    public void DuplicateId_Throws()
    {
        var error = ParseError(
            """
            { "id": "same", "type": "Input" },
            { "id": "same", "type": "Paragraph" }
            """
        );

        Assert.Equal("$.data.layout[1]", error.Path);
        Assert.Equal(
            "Component \"same\" at $.data.layout[1] on page \"page\" in layout \"layout\": the id is already used by the component at $.data.layout[0].",
            error.Message
        );
    }

    [Fact]
    public void TabsAndCardsWithoutChildren_HaveNoChildren()
    {
        var page = Parse(
            """
            { "id": "tabs", "type": "Tabs", "tabs": [{ "id": "a" }, { "id": "b", "children": null }] },
            { "id": "cards", "type": "Cards", "cards": [{}, { "children": null }] }
            """
        );

        var tabs = Assert.IsType<TabsComponent>(page.ChildComponents[0]);
        Assert.All(tabs.Tabs, tab => Assert.Empty(tab.Children));
        Assert.Empty(tabs.Children);
        var cards = Assert.IsType<CardsComponent>(page.ChildComponents[1]);
        Assert.All(cards.Cards, card => Assert.Empty(card.Children));
        Assert.Empty(cards.Children);
    }

    [Fact]
    public void GridRowWithNullCells_HasNoCells()
    {
        var page = Parse(
            """
            { "id": "grid", "type": "Grid", "rows": [{ "cells": null }, { "cells": [{ "component": "child" }] }] },
            { "id": "child", "type": "Input" }
            """
        );

        var grid = Assert.IsType<GridComponent>(Assert.Single(page.ChildComponents));
        Assert.Empty(grid.Rows[0].Cells);
        Assert.Equal(["child"], grid.Children.Select(c => c.Id));
    }

    [Fact]
    public void RepeatingGroupRowWithNullCells_HasNoCells()
    {
        var page = Parse(
            """
            {
              "id": "group",
              "type": "RepeatingGroup",
              "dataModelBindings": { "group": "rows" },
              "children": ["child"],
              "rowsBefore": [{ "cells": null }, { "cells": [{ "component": "before" }] }],
              "rowsAfter": [{ "cells": null }]
            },
            { "id": "child", "type": "Input" },
            { "id": "before", "type": "Paragraph" }
            """
        );

        var group = Assert.IsType<RepeatingGroupComponent>(Assert.Single(page.ChildComponents));
        Assert.Empty(group.RowsBefore[0].Cells);
        Assert.Equal(["before"], group.BeforeChildren.Select(c => c.Id));
        Assert.Equal(["child"], group.RepeatingChildren.Select(c => c.Id));
        Assert.Empty(Assert.Single(group.RowsAfter).Cells);
    }

    [Theory]
    [InlineData("""{ "id": "grid", "type": "Grid", "rows": [{}] }""", "rows")]
    [InlineData(
        """{ "id": "grid", "type": "RepeatingGroup", "dataModelBindings": { "group": "rows" }, "children": [], "rowsAfter": [{}] }""",
        "rowsAfter"
    )]
    public void GridRowWithoutCells_Throws(string component, string propertyName)
    {
        var error = ParseError(component);

        Assert.Contains($"Each row in \"{propertyName}\" must have a \"cells\" array.", error.Message);
    }

    [Fact]
    public void InvalidCell_Throws_WithPathToTheCell()
    {
        var error = ParseError("""{ "id": "grid", "type": "Grid", "rows": [{ "cells": [1] }] }""");

        var inner = Assert.IsType<JsonException>(error.InnerException);
        Assert.Equal("$[0].cells[0]", inner.Path);
    }

    [Fact]
    public void InvalidLeafComponent_Throws_WithLocationOnce()
    {
        var error = ParseError("""{ "id": "map", "type": "Map", "dataModelBindings": { "foo": "bar" } }""");

        Assert.Equal(
            "Component \"map\" at $.data.layout[0] on page \"page\" in layout \"layout\": has unknown 'dataModelBindings.foo'.",
            error.Message
        );
    }

    [Fact]
    public void InvalidComponent_Throws_WithLocationAndInnerException()
    {
        var error = ParseError(
            """
            { "id": "ok", "type": "Input" },
            { "id": "grid", "type": "Grid" }
            """
        );

        Assert.Equal("$.data.layout[1]", error.Path);
        Assert.Contains("Component \"grid\" at $.data.layout[1]", error.Message);
        Assert.Contains("must have a \"rows\" property", error.Message);
        Assert.IsType<JsonException>(error.InnerException);
    }

    [Fact]
    public void ComponentWithoutId_Throws_WithIndex()
    {
        var error = ParseError("""{ "type": "Input" }""");

        Assert.Equal("$.data.layout[0]", error.Path);
        Assert.Contains("Component at $.data.layout[0]", error.Message);
    }

    [Fact]
    public void Create_FindsTopLevelComponents()
    {
        var child = Leaf("child");
        var group = Group("group", child);
        var other = Leaf("other");

        var page = PageComponent.Create("page", "layout", Expression.False, [child, group, other]);

        Assert.Equal(["group", "other"], page.ChildComponents.Select(c => c.Id));
        Assert.Equal(["child", "group", "other"], page.AllComponents.Select(c => c.Id));
    }

    [Fact]
    public void Create_ChildWithTwoParents_Throws()
    {
        var child = Leaf("child");

        var error = Assert.Throws<ArgumentException>(() =>
            PageComponent.Create("page", "layout", Expression.False, [child, Group("a", child), Group("b", child)])
        );

        Assert.Contains("has two parents", error.Message);
    }

    private static UnknownComponent Leaf(string id) =>
        new()
        {
            Id = id,
            PageId = "page",
            LayoutId = "layout",
            Type = "Input",
            Hidden = Expression.False,
            RemoveWhenHidden = Expression.False,
            Required = Expression.False,
            ReadOnly = Expression.False,
            DataModelBindings = ImmutableDictionary<string, ModelBinding>.Empty,
            TextResourceBindings = ImmutableDictionary<string, Expression>.Empty,
        };

    private static NonRepeatingGroupComponent Group(string id, params BaseLayoutComponent[] children) =>
        new()
        {
            Id = id,
            PageId = "page",
            LayoutId = "layout",
            Type = "Group",
            Hidden = Expression.False,
            RemoveWhenHidden = Expression.False,
            Required = Expression.False,
            ReadOnly = Expression.False,
            DataModelBindings = ImmutableDictionary<string, ModelBinding>.Empty,
            TextResourceBindings = ImmutableDictionary<string, Expression>.Empty,
            Children = [.. children],
        };
}
